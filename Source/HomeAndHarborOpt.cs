using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Xml.Linq;
using Barotrauma;
using Barotrauma.Items.Components;
using Barotrauma.Plugins;
using HarmonyLib;
using MonoMod.RuntimeDetour;

namespace BaroTurbo;

internal sealed partial class HomeAndHarborOpt : ITurboModule
{
    public string Name => "HomeAndHarborOpt";
    public int PatchedCount => state?.PatchedCount ?? 0;
    public bool IncludeInProfilerSummary(bool isSkipped) => IsDlcBound || isSkipped;
    internal static bool IsDlcBound => state is { } s && s.Asm.TryGetTarget(out _);
    internal static int BoundPatchCount => state?.PatchedCount ?? 0;

    private static readonly Identifier RanchingFenceId = "ranchingfence".ToIdentifier();
    private static readonly object bindLock = new();
    private static readonly ConditionalWeakTable<Assembly, object> unloadedDlcAssemblies = new();
    private static readonly ConditionalWeakTable<AssemblyLoadContext, object> subscribedAlcs = new();
    private static readonly object unloadedMarker = new();
    private static volatile bool enabled;
    private static int tickProbeCounter;
    private static volatile BoundState? state;
    private static WeakReference<Assembly>? lastProbedAsm;

    internal static long ResGenFastHits;
    internal static long ResearchMgrFastHits;
    internal static long OffscreenUiSkips;
    internal static long CreatureUpdateFastHits;

    private readonly struct ImmArrOps<TArr, TElem>
    {
        public readonly Func<TArr, bool> IsDef =
            BindCall<Func<TArr, bool>>(typeof(TArr).GetProperty("IsDefault")!.GetGetMethod()!);
        public readonly Func<TArr, int> Len =
            BindCall<Func<TArr, int>>(typeof(TArr).GetProperty("Length")!.GetGetMethod()!);
        public readonly Func<TArr, int, TElem> Get =
            BindCall<Func<TArr, int, TElem>>(typeof(TArr).GetMethod("get_Item", new[] { typeof(int) })!);

        public ImmArrOps() { }
    }

    private sealed class CiComparer<TCi, TProdArr, TProd, TReqArr, TReq> : IEqualityComparer<TCi>
        where TCi : struct
        where TProd : struct, IEquatable<TProd>
        where TReq : struct, IEquatable<TReq>
    {
        private readonly Func<TCi, Identifier> getRes = FieldGet<TCi, Identifier>("ResourceIdentifier");
        private readonly Func<TCi, Identifier> getOut = FieldGet<TCi, Identifier>("OutputResource");
        private readonly Func<TCi, bool> getEn = FieldGet<TCi, bool>("EnabledByDefault");
        private readonly Func<TCi, TProdArr> getCons = FieldGet<TCi, TProdArr>("ConsumedItems");
        private readonly Func<TCi, TProdArr> getProd = FieldGet<TCi, TProdArr>("ProducedItems");
        private readonly Func<TCi, TReqArr> getReq = FieldGet<TCi, TReqArr>("Requirements");
        private readonly ImmArrOps<TProdArr, TProd> prodOps = new();
        private readonly ImmArrOps<TReqArr, TReq> reqOps = new();

        public bool Equals(TCi x, TCi y) =>
            getEn(x) == getEn(y) &&
            getRes(x) == getRes(y) &&
            getOut(x) == getOut(y) &&
            ArrEq(getCons(x), getCons(y), prodOps) &&
            ArrEq(getProd(x), getProd(y), prodOps) &&
            ArrEq(getReq(x), getReq(y), reqOps);

        public int GetHashCode(TCi obj)
        {
            unchecked
            {
                int h = 17;
                h = h * 31 + getRes(obj).GetHashCode();
                h = h * 31 + getOut(obj).GetHashCode();
                h = h * 31 + (getEn(obj) ? 1 : 0);
                h = HashArr(h, getCons(obj), prodOps);
                h = HashArr(h, getProd(obj), prodOps);
                return HashArr(h, getReq(obj), reqOps);
            }
        }

        private static bool ArrEq<TArr, TElem>(TArr a, TArr b, in ImmArrOps<TArr, TElem> ops)
            where TElem : struct, IEquatable<TElem>
        {
            if (EqualityComparer<TArr>.Default.Equals(a, b)) { return true; }
            bool da = ops.IsDef(a);
            if (da != ops.IsDef(b)) { return false; }
            if (da) { return true; }
            int len = ops.Len(a);
            if (len != ops.Len(b)) { return false; }
            for (int i = 0; i < len; i++)
            {
                if (!ops.Get(a, i).Equals(ops.Get(b, i))) { return false; }
            }
            return true;
        }

        private static int HashArr<TArr, TElem>(int h, TArr arr, in ImmArrOps<TArr, TElem> ops)
            where TElem : struct
        {
            if (ops.IsDef(arr)) { return h; }
            unchecked
            {
                int len = ops.Len(arr);
                h = h * 31 + len;
                for (int i = 0; i < len; i++) { h = h * 31 + ops.Get(arr, i).GetHashCode(); }
                return h;
            }
        }
    }

    private sealed class CreatureHelper<TComp> where TComp : ItemComponent
    {
        private readonly Func<TComp, double> getRefresh = FieldGet<TComp, double>("refreshTimer");
        private readonly Action<TComp, double> setRefresh = FieldSet<TComp, double>("refreshTimer");
        private readonly Func<TComp, float> getFeed = FieldGet<TComp, float>("feedTimer");
        private readonly Action<TComp, float> setFeed = FieldSet<TComp, float>("feedTimer");
        private readonly Action<TComp, float> updateCreatures =
            MethodCall<Action<TComp, float>>(typeof(TComp), "UpdateCreatures", typeof(float));
        private readonly Func<TComp, List<Character>> getNewList = FieldGet<TComp, List<Character>>("newCharacterList");
        private readonly Func<TComp, List<Character>> getInPen = FieldGet<TComp, List<Character>>("charactersInPen");
        private readonly Func<TComp, List<Item>> getFences = FieldGet<TComp, List<Item>>("fences");
        private readonly Func<TComp, IEnumerable<Character>> getCreaturesInPen =
            BindCall<Func<TComp, IEnumerable<Character>>>(AccessTools.PropertyGetter(typeof(TComp), "CreaturesInPen")!);
        private readonly Action<TComp, IEnumerable<Character>> refreshRg =
            MethodCall<Action<TComp, IEnumerable<Character>>>(typeof(TComp), "RefreshResourceGenerator", typeof(IEnumerable<Character>));
        private readonly Func<TComp, int> getLastStep = FieldGet<TComp, int>("lastSavedWorldStep");
        private readonly Action<TComp, int> setLastStep = FieldSet<TComp, int>("lastSavedWorldStep");
        private readonly Action<TComp, int> checkWorldSteps =
            MethodCall<Action<TComp, int>>(typeof(TComp), "CheckCreaturesAfterWorldStepChanges", typeof(int));
        private readonly Action<TComp> feedCreatures = MethodCall<Action<TComp>>(typeof(TComp), "FeedCreatures");
        private readonly Action<TComp, bool> setRgActive;

        public CreatureHelper(PropertyInfo pRg)
        {
            ParameterExpression pC = Expression.Parameter(typeof(TComp), "c");
            ParameterExpression pV = Expression.Parameter(typeof(bool), "v");
            setRgActive = Expression.Lambda<Action<TComp, bool>>(
                Expression.Assign(Expression.Property(Expression.Property(pC, pRg), "IsActive"), pV), pC, pV).Compile();
        }

        public void Update(ItemComponent compObj, float deltaTime, BoundState s)
        {
            TComp comp = (TComp)compObj;
            if (comp.HasStatusEffectsOfType(ActionType.OnActive)) { comp.ApplyStatusEffects(ActionType.OnActive, deltaTime); }
            double refreshTimer = getRefresh(comp) - deltaTime;
            setRefresh(comp, refreshTimer);
            setFeed(comp, getFeed(comp) - deltaTime);

            Item item = comp.Item;
            Submarine? sub = item.Submarine;
            Hull? hull = item.CurrentHull;
            if (sub != null && sub.Info is { IsOutpost: true } && hull != null &&
                (item.GetComponent<Holdable>() is not { } holdable || holdable.IsAttached))
            {
                hull.TemporaryAvoidStayingTime = 5f;
                bool isClient = GameMain.NetworkMember is { IsClient: true };
                if (refreshTimer <= 0.0)
                {
                    List<Character> newList = getNewList(comp);
                    List<Character> inPen = getInPen(comp);
                    newList.Clear();
                    var charList = Character.CharacterList;
                    for (int i = 0; i < charList.Count; i++)
                    {
                        Character c = charList[i];
                        if (c.CurrentHull == hull && !c.IsDead && !c.Removed) { newList.Add(c); }
                    }

                    bool changed = newList.Count != inPen.Count;
                    for (int i = 0; !changed && i < newList.Count; i++)
                    {
                        if (!ReferenceEquals(newList[i], inPen[i])) { changed = true; }
                    }

                    if (changed)
                    {
                        inPen.Clear();
                        for (int i = 0; i < newList.Count; i++) { inPen.Add(newList[i]); }
                        refreshRg(comp, getCreaturesInPen(comp));
#if CLIENT
                        if (s.Ui is { } uiBindings &&
                            uiBindings.GetUiInstance() is { } ui &&
                            uiBindings.GetUiOverview(ui) is { } ov)
                        {
                            uiBindings.CallOverviewRefresh(ov);
                        }
#endif
                    }

                    if (!isClient)
                    {
                        List<Item> fences = getFences(comp);
                        fences.Clear();
                        if (hull.GetConnectedHulls(includingThis: true, 0, ignoreClosedGaps: true) is HashSet<Hull> connectedHulls)
                        {
                            var allItems = Item.ItemList;
                            for (int i = 0; i < allItems.Count; i++)
                            {
                                Item it = allItems[i];
                                if (it.CurrentHull is { } ih &&
                                    connectedHulls.Contains(ih) &&
                                    sub.IsEntityFoundOnThisSub(it, true) &&
                                    it.HasTag(RanchingFenceId))
                                {
                                    fences.Add(it);
                                }
                            }
                        }
                    }
                    setRefresh(comp, 2.0);
                }

                setRgActive(comp, true);
                if (!isClient)
                {
                    if (GameMain.GameSession?.Campaign?.Map is { } map && map.WorldStepCount > getLastStep(comp))
                    {
                        checkWorldSteps(comp, map.WorldStepCount - getLastStep(comp));
                        setLastStep(comp, map.WorldStepCount);
                    }
                    feedCreatures(comp);
                    updateCreatures(comp, deltaTime);
                }
                CreatureUpdateFastHits++;
                return;
            }

            setRgActive(comp, false);
            CreatureUpdateFastHits++;
        }
    }

    private delegate bool TryGetResearchManagerOrig<TResMgr>(CampaignMode? campaignMode, out TResMgr? researchManager)
        where TResMgr : class;

    private sealed class ResearchManagerHelper<TResMgr> where TResMgr : class
    {
        private readonly WeakReference<Assembly> asm;
        private readonly Func<TResMgr> create;

        public ResearchManagerHelper(Assembly dlcAsm, ConstructorInfo ctor)
        {
            asm = new WeakReference<Assembly>(dlcAsm);
            create = Expression.Lambda<Func<TResMgr>>(
                Expression.New(ctor, Expression.Constant(null, typeof(XElement)))).Compile();
        }

        public bool HookedTryGet(TryGetResearchManagerOrig<TResMgr> orig, CampaignMode? campaignMode, out TResMgr? researchManager)
        {
            if (campaignMode == null)
            {
                researchManager = null;
                return false;
            }
            if (asm.TryGetTarget(out Assembly? dlcAsm))
            {
                ExtraFields extraFields = ExtraFieldExtensions.GetExtraFields(campaignMode, dlcAsm);
                if (extraFields.TryGet<TResMgr>("ResearchManager", out TResMgr? existing) && existing != null)
                {
                    researchManager = existing;
                    ResearchMgrFastHits++;
                    return true;
                }
                TResMgr created = create();
                extraFields.Set("ResearchManager", created);
                researchManager = created;
                return true;
            }
            return orig(campaignMode, out researchManager);
        }
    }

    private sealed class BoundState
    {
        public readonly WeakReference<Assembly> Asm;
        public readonly Harmony DlcHarmony = new("BaroTurbo.HomeAndHarborOpt");
        public int PatchedCount;
        public Type? ResearchManagerType;
        public IDisposable? ResearchManagerHook;
        public bool FastHashComparerActive;
        public Action? RestoreHashCacheComparer;
        public Action<ItemComponent, float, BoundState>? UpdateCreature;
#if CLIENT
        public ClientUiBindings? Ui;
        public readonly HashSet<GUIComponent> DeferredRecalcBoxes = new();
        public WeakReference<object>? ResearchCacheUi;
        public (float Decrease, float Increase) CachedResearchGen;
        public double ResearchCacheNextTime;
        public bool AllowResearchCache;
        public bool OverviewDirty;
        public bool IndicatorsDirty;
#endif

        public BoundState(Assembly asm) => Asm = new WeakReference<Assembly>(asm);

        public void ClearPerRound()
        {
#if CLIENT
            DeferredRecalcBoxes.Clear();
            ResearchCacheUi = null;
            CachedResearchGen = default;
            ResearchCacheNextTime = 0.0;
            OverviewDirty = false;
            IndicatorsDirty = false;
#endif
        }

        public void DisposeBeforeDetach()
        {
            IDisposable? rmHook = ResearchManagerHook;
            ResearchManagerHook = null;
            if (rmHook != null)
            {
                try { rmHook.Dispose(); }
                catch (Exception ex) { BaroTurboPlugin.LogWarning($"HomeAndHarborOpt ResearchManager unhook failed: {ex.Message}"); }
            }
            try { DlcHarmony.UnpatchSelf(); }
            catch (Exception ex) { BaroTurboPlugin.LogWarning($"HomeAndHarborOpt unpatch failed: {ex.Message}"); }
        }

        public void FinishDispose()
        {
            Action? restore = RestoreHashCacheComparer;
            RestoreHashCacheComparer = null;
            if (restore != null)
            {
                try { restore(); }
                catch (Exception ex) { BaroTurboPlugin.LogWarning($"HomeAndHarborOpt hash cache restore failed: {ex.Message}"); }
            }
        }
    }

    public void Apply(Harmony harmony)
    {
        lock (bindLock)
        {
            enabled = true;
            lastProbedAsm = null;
            ProbeAndBindLocked();
        }
    }

    public void OnUnpatched()
    {
        lock (bindLock)
        {
            enabled = false;
            lastProbedAsm = null;
            UnbindLocked();
        }
    }

    public void ResetCounters()
    {
        ResGenFastHits = 0;
        ResearchMgrFastHits = 0;
        OffscreenUiSkips = 0;
        CreatureUpdateFastHits = 0;
    }

    public void OnRoundBoundary()
    {
        state?.ClearPerRound();
        if (enabled) { ProbeAndBindIfChanged(); }
    }

    internal static void OnTick(bool roundRunning)
    {
        if (!enabled) { return; }
        if ((++tickProbeCounter & 127) == 0) { ProbeAndBindIfChanged(); }
    }

    public string GetSummary()
    {
        if (!ThirdPartyModFingerprintGuard.Enabled) { return "disabled by modopts setting"; }
        BoundState? s = state;
        if (s == null || !s.Asm.TryGetTarget(out _)) { return "DLC not loaded"; }
        return $"hashFast={s.FastHashComparerActive}, resGen={ResGenFastHits:N0}, " +
               $"resMgr={ResearchMgrFastHits:N0}, offscreenSkip={OffscreenUiSkips:N0}, creatureUpd={CreatureUpdateFastHits:N0}";
    }

    private static Assembly? FindLoadedDlcAssembly()
    {
#if CLIENT
        const string expectedName = "HomeAndHarborClient";
#else
        const string expectedName = "HomeAndHarborServer";
#endif
        Assembly? found = null;
        foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (string.Equals(asm.GetName().Name, expectedName, StringComparison.Ordinal) &&
                !unloadedDlcAssemblies.TryGetValue(asm, out _))
            {
                found = asm;
            }
        }
        return found;
    }

    private static void ProbeAndBindIfChanged()
    {
        lock (bindLock)
        {
            ProbeAndBindLocked();
        }
    }

    private static void ProbeAndBindLocked()
    {
        if (!enabled || !ThirdPartyModFingerprintGuard.Enabled)
        {
            lastProbedAsm = null;
            if (state != null) { UnbindLocked(); }
            return;
        }

        Assembly? found = FindLoadedDlcAssembly();
        if (found == null)
        {
            lastProbedAsm = null;
            if (state != null) { UnbindLocked(); }
            return;
        }
        if (lastProbedAsm != null && lastProbedAsm.TryGetTarget(out Assembly? prev) && ReferenceEquals(prev, found))
        {
            return;
        }
        UnbindLocked();
        lastProbedAsm = new WeakReference<Assembly>(found);
        TryBindLocked(found);
    }

    private static void OnDlcUnloading(WeakReference<Assembly> asmRef)
    {
        lock (bindLock)
        {
            if (!asmRef.TryGetTarget(out Assembly? unloadedAsm)) { return; }
            unloadedDlcAssemblies.AddOrUpdate(unloadedAsm, unloadedMarker);
            if (state is { } s && s.Asm.TryGetTarget(out Assembly? boundAsm) && ReferenceEquals(boundAsm, unloadedAsm))
            {
                lastProbedAsm = null;
                UnbindLocked();
            }
        }
    }

    private static void UnbindLocked()
    {
        ThirdPartyModFingerprintGuard.RemoveSkippedByPrefix("HomeAndHarbor::");
        BoundState? prev = state;
        prev?.DisposeBeforeDetach();
        state = null;
        prev?.FinishDispose();
    }

    private static void EnsureAlcUnloadTracking(Assembly dlcAsm)
    {
        if (AssemblyLoadContext.GetLoadContext(dlcAsm) is { } alc &&
            alc != AssemblyLoadContext.Default &&
            !subscribedAlcs.TryGetValue(alc, out _))
        {
            subscribedAlcs.Add(alc, unloadedMarker);
            var asmRef = new WeakReference<Assembly>(dlcAsm);
            alc.Unloading += _ => OnDlcUnloading(asmRef);
        }
    }

    private static void TryBindLocked(Assembly dlcAsm)
    {
        var s = new BoundState(dlcAsm);

        try
        {
            Type? rgType = dlcAsm.GetType("HomeAndHarbor.ResourceGenerator");
            if (rgType?.GetNestedType("ConvertedItem", BindingFlags.Public | BindingFlags.NonPublic) is { IsValueType: true } ciType)
            {
                s.PatchedCount += BindConvertedItemGetHash(s, ciType);
            }
        }
        catch (Exception ex) { BaroTurboPlugin.LogWarning($"HomeAndHarborOpt (ConvertedItem) bind failed: {ex.Message}"); }

        try
        {
            s.ResearchManagerType = dlcAsm.GetType("HomeAndHarbor.ResearchManager");
            if (s.ResearchManagerType != null)
            {
                MethodInfo? mTryGet = AccessTools.Method(
                    s.ResearchManagerType,
                    "TryGetResearchManagerForCampaign",
                    new[] { typeof(CampaignMode), s.ResearchManagerType.MakeByRefType() });
                if (ThirdPartyModFingerprintGuard.VerifyCSharpMethod("HomeAndHarbor::ResearchManager.TryGetResearchManagerForCampaign", mTryGet) &&
                    mTryGet != null)
                {
                    ConstructorInfo? ctor = s.ResearchManagerType.GetConstructor(
                        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance,
                        null,
                        new[] { typeof(XElement) },
                        null);
                    if (ctor == null)
                    {
                        BaroTurboPlugin.LogWarning("HomeAndHarborOpt (ResearchManager): missing ResearchManager(XElement) constructor.");
                    }
                    else
                    {
                        Type helperType = typeof(ResearchManagerHelper<>).MakeGenericType(s.ResearchManagerType);
                        object helper = Activator.CreateInstance(helperType, dlcAsm, ctor)!;
                        MethodInfo mHook = helperType.GetMethod(nameof(ResearchManagerHelper<object>.HookedTryGet))!;
                        s.ResearchManagerHook = new Hook(mTryGet, mHook, helper);
                        s.PatchedCount++;
                    }
                }
            }
        }
        catch (Exception ex) { BaroTurboPlugin.LogWarning($"HomeAndHarborOpt (ResearchManager) bind failed: {ex.Message}"); }

#if CLIENT
        try { s.PatchedCount += BindClientUi(s, dlcAsm); }
        catch (Exception ex) { BaroTurboPlugin.LogWarning($"HomeAndHarborOpt (ClientUI) bind failed: {ex.Message}"); }
#endif

        try
        {
            if (dlcAsm.GetType("HomeAndHarbor.CreatureResourceGeneratorComponent") is { } creatureType &&
                AccessTools.Property(creatureType, "ResourceGenerator") is { } pRg &&
                AccessTools.Method(creatureType, nameof(ItemComponent.Update), new[] { typeof(float), typeof(Camera) }) is { } mUpd &&
                ThirdPartyModFingerprintGuard.VerifyCSharpMethod("HomeAndHarbor::CreatureResourceGeneratorComponent.Update", mUpd))
            {
                Type hType = typeof(CreatureHelper<>).MakeGenericType(creatureType);
                s.UpdateCreature = (Action<ItemComponent, float, BoundState>)Delegate.CreateDelegate(
                    typeof(Action<ItemComponent, float, BoundState>), Activator.CreateInstance(hType, pRg)!, hType.GetMethod("Update")!);
                s.PatchedCount += PatchPrefix(s, mUpd, nameof(Pre_CreatureResourceGenerator_Update));
            }
        }
        catch (Exception ex) { BaroTurboPlugin.LogWarning($"HomeAndHarborOpt (CreatureGenerator) bind failed: {ex.Message}"); }

        if (s.PatchedCount == 0)
        {
            return;
        }

        EnsureAlcUnloadTracking(dlcAsm);
        if (unloadedDlcAssemblies.TryGetValue(dlcAsm, out _))
        {
            s.DisposeBeforeDetach();
            s.FinishDispose();
            return;
        }
        state = s;
    }

    private static int BindConvertedItemGetHash(BoundState s, Type ciType)
    {
        FieldInfo? vanillaCache = ciType.GetField("HashCache", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        MethodInfo? mGetHash = ciType.GetMethod("GetHash", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, Type.EmptyTypes, null);
        FieldInfo? fCons = ciType.GetField("ConsumedItems");
        FieldInfo? fReq = ciType.GetField("Requirements");
        if (vanillaCache == null || mGetHash == null || fCons == null || fReq == null) { return 0; }
        if (!ThirdPartyModFingerprintGuard.VerifyCSharpStructLayout("HomeAndHarbor::ConvertedItem.Layout", ciType) ||
            !ThirdPartyModFingerprintGuard.VerifyCSharpMethod("HomeAndHarbor::ConvertedItem.GetHash", mGetHash))
        {
            return 0;
        }

        object? hashCache = vanillaCache.GetValue(null);
        if (hashCache == null) { return 0; }

        Type cacheType = hashCache.GetType();
        if (!cacheType.IsGenericType || cacheType.GetGenericTypeDefinition() != typeof(Dictionary<,>))
        {
            BaroTurboPlugin.LogWarning($"HomeAndHarborOpt (ConvertedItem): unexpected HashCache type {cacheType.FullName}.");
            return 0;
        }

        Type prodArr = fCons.FieldType;
        Type reqArr = fReq.FieldType;
        Type comparerType = typeof(CiComparer<,,,,>).MakeGenericType(
            ciType, prodArr, prodArr.GetGenericArguments()[0], reqArr, reqArr.GetGenericArguments()[0]);
        FieldInfo? fComparer = cacheType.GetField("_comparer", BindingFlags.Instance | BindingFlags.NonPublic);
        MethodInfo? mClear = cacheType.GetMethod("Clear", Type.EmptyTypes);
        if (fComparer == null || fComparer.IsInitOnly || !fComparer.FieldType.IsAssignableFrom(comparerType) || mClear == null)
        {
            BaroTurboPlugin.LogWarning($"HomeAndHarborOpt (ConvertedItem): incompatible HashCache internals on {cacheType.FullName}.");
            return 0;
        }

        object comparer = Activator.CreateInstance(comparerType)!;
        object? prevComparer = fComparer.GetValue(hashCache);
        mClear.Invoke(hashCache, null);
        fComparer.SetValue(hashCache, comparer);
        s.FastHashComparerActive = true;
        s.RestoreHashCacheComparer = () =>
        {
            mClear.Invoke(hashCache, null);
            fComparer.SetValue(hashCache, prevComparer);
        };
        return 1;
    }

    private static bool Pre_CreatureResourceGenerator_Update(ItemComponent __instance, float deltaTime)
    {
        BoundState? s = state;
        if (s?.UpdateCreature is not { } upd) { return true; }
        upd(__instance, deltaTime, s);
        return false;
    }

    private static TDel MethodCall<TDel>(Type type, string name, params Type[] paramTypes) where TDel : Delegate =>
        BindCall<TDel>(AccessTools.Method(type, name, paramTypes) ?? throw new MissingMethodException(type.FullName, name));

    private static int PatchPrefix(BoundState s, MethodInfo? target, string? prefixName)
    {
        if (target == null || prefixName == null) { return 0; }
        s.DlcHarmony.Patch(target, prefix: new HarmonyMethod(typeof(HomeAndHarborOpt), prefixName) { priority = Priority.Last });
        return 1;
    }

    private static Expression Conv(Expression expr, Type targetType) =>
        expr.Type == targetType ? expr : Expression.Convert(expr, targetType);

    private static Func<TObj, TVal> FieldGet<TObj, TVal>(string name) => FieldGet<TObj, TVal>(typeof(TObj), name);
    private static Action<TObj, TVal> FieldSet<TObj, TVal>(string name) => FieldSet<TObj, TVal>(typeof(TObj), name);

    private static Func<TObj, TVal> FieldGet<TObj, TVal>(Type type, string name)
    {
        FieldInfo f = AccessTools.Field(type, name) ?? throw new MissingFieldException(type.FullName, name);
        ParameterExpression p = Expression.Parameter(typeof(TObj), "o");
        Expression body = Conv(Expression.Field(Conv(p, type), f), typeof(TVal));
        return Expression.Lambda<Func<TObj, TVal>>(body, p).Compile();
    }

    private static Action<TObj, TVal> FieldSet<TObj, TVal>(Type type, string name)
    {
        FieldInfo f = AccessTools.Field(type, name) ?? throw new MissingFieldException(type.FullName, name);
        ParameterExpression p = Expression.Parameter(typeof(TObj), "o");
        ParameterExpression v = Expression.Parameter(typeof(TVal), "v");
        Expression body = Expression.Assign(Expression.Field(Conv(p, type), f), Conv(v, f.FieldType));
        return Expression.Lambda<Action<TObj, TVal>>(body, p, v).Compile();
    }

    private static TDel BindCall<TDel>(MethodInfo m) where TDel : Delegate
    {
        MethodInfo invoke = typeof(TDel).GetMethod("Invoke")!;
        ParameterInfo[] dp = invoke.GetParameters();
        ParameterInfo[] mp = m.GetParameters();
        var ps = new ParameterExpression[dp.Length];
        for (int i = 0; i < dp.Length; i++) { ps[i] = Expression.Parameter(dp[i].ParameterType); }

        int offset = m.IsStatic ? 0 : 1;
        var args = new Expression[mp.Length];
        for (int i = 0; i < mp.Length; i++) { args[i] = Conv(ps[i + offset], mp[i].ParameterType); }

        Expression call = m.IsStatic ? Expression.Call(m, args) : Expression.Call(Conv(ps[0], m.DeclaringType!), m, args);
        if (invoke.ReturnType != typeof(void)) { call = Conv(call, invoke.ReturnType); }
        return Expression.Lambda<TDel>(call, ps).Compile();
    }
}
