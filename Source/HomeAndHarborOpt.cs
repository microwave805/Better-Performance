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
    private static readonly object unloadedMarker = new();
    private static volatile bool enabled;
    private static int tickProbeCounter;
    private static volatile BoundState? state;
    private static WeakReference<Assembly>? lastProbedAsm;

    internal static long ResGenFastHits;
    internal static long ResearchMgrFastHits;
    internal static long OffscreenUiSkips;
    internal static long CreatureUpdateFastHits;

    private sealed class CreatureHelper
    {
        private readonly Func<ItemComponent, double> getRefresh;
        private readonly Action<ItemComponent, double> setRefresh;
        private readonly Func<ItemComponent, float> getFeed;
        private readonly Action<ItemComponent, float> setFeed;
        private readonly Action<ItemComponent, float> updateCreatures;
        private readonly Func<ItemComponent, List<Character>> getNewList;
        private readonly Func<ItemComponent, List<Character>> getInPen;
        private readonly Func<ItemComponent, List<Item>> getFences;
        private readonly Func<ItemComponent, IEnumerable<Character>> getCreaturesInPen;
        private readonly Action<ItemComponent, IEnumerable<Character>> refreshRg;
        private readonly Func<ItemComponent, int> getLastStep;
        private readonly Action<ItemComponent, int> setLastStep;
        private readonly Action<ItemComponent, int> checkWorldSteps;
        private readonly Action<ItemComponent> feedCreatures;
        private readonly Action<ItemComponent, bool> setRgActive;

        public CreatureHelper(Type creatureType, PropertyInfo pRg)
        {
            getRefresh = FieldGet<ItemComponent, double>(creatureType, "refreshTimer");
            setRefresh = FieldSet<ItemComponent, double>(creatureType, "refreshTimer");
            getFeed = FieldGet<ItemComponent, float>(creatureType, "feedTimer");
            setFeed = FieldSet<ItemComponent, float>(creatureType, "feedTimer");
            updateCreatures = MethodCall<Action<ItemComponent, float>>(creatureType, "UpdateCreatures", typeof(float));
            getNewList = FieldGet<ItemComponent, List<Character>>(creatureType, "newCharacterList");
            getInPen = FieldGet<ItemComponent, List<Character>>(creatureType, "charactersInPen");
            getFences = FieldGet<ItemComponent, List<Item>>(creatureType, "fences");
            getCreaturesInPen = BindCall<Func<ItemComponent, IEnumerable<Character>>>(
                AccessTools.PropertyGetter(creatureType, "CreaturesInPen")
                    ?? throw new MissingMethodException(creatureType.FullName, "get_CreaturesInPen"));
            refreshRg = MethodCall<Action<ItemComponent, IEnumerable<Character>>>(
                creatureType, "RefreshResourceGenerator", typeof(IEnumerable<Character>));
            getLastStep = FieldGet<ItemComponent, int>(creatureType, "lastSavedWorldStep");
            setLastStep = FieldSet<ItemComponent, int>(creatureType, "lastSavedWorldStep");
            checkWorldSteps = MethodCall<Action<ItemComponent, int>>(
                creatureType, "CheckCreaturesAfterWorldStepChanges", typeof(int));
            feedCreatures = MethodCall<Action<ItemComponent>>(creatureType, "FeedCreatures");

            ParameterExpression pC = Expression.Parameter(typeof(ItemComponent), "c");
            ParameterExpression pV = Expression.Parameter(typeof(bool), "v");
            setRgActive = Expression.Lambda<Action<ItemComponent, bool>>(
                Expression.Assign(
                    Expression.Property(Expression.Property(Conv(pC, creatureType), pRg), "IsActive"),
                    pV),
                pC, pV).Compile();
        }

        public void Update(ItemComponent comp, float deltaTime, BoundState s)
        {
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

    private sealed class BoundState
    {
        public readonly WeakReference<Assembly> Asm;
        public readonly Harmony DlcHarmony = new("BaroTurbo.HomeAndHarborOpt");
        public int PatchedCount;
        public Type? ResearchManagerType;
        public Func<object>? CreateResearchManager;
        public bool FastHashComparerActive;
        public Action? RestoreHashCacheComparer;
        public Action<ItemComponent, float, BoundState>? UpdateCreature;
        public WeakReference<AssemblyLoadContext>? SubscribedAlc;
        public Action<AssemblyLoadContext>? UnloadHandler;
#if CLIENT
        public ClientUiBindings? Ui;
        public readonly HashSet<GUIComponent> DeferredRecalcBoxes = new();
        public WeakReference<object>? ResearchCacheUi;
        public (float Decrease, float Increase) CachedResearchGen;
        public double ResearchCacheNextTime;
        public bool AllowResearchCache;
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
            IndicatorsDirty = false;
#endif
        }

        public void DisposeBeforeDetach()
        {
            BaroTurboPlugin.SafeUnpatchAll(DlcHarmony);
        }

        public void FinishDispose()
        {
            WeakReference<AssemblyLoadContext>? alcRef = SubscribedAlc;
            Action<AssemblyLoadContext>? handler = UnloadHandler;
            SubscribedAlc = null;
            UnloadHandler = null;
            if (alcRef != null && handler != null && alcRef.TryGetTarget(out AssemblyLoadContext? alc))
            {
                try { alc.Unloading -= handler; }
                catch (Exception ex) { BaroTurboPlugin.LogWarning($"HomeAndHarborOpt ALC unsubscribe failed: {ex.Message}"); }
            }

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

    internal static void ClearUnloadTracking()
    {
        lock (bindLock)
        {
            unloadedDlcAssemblies.Clear();
        }
    }

    private static void EnsureAlcUnloadTracking(BoundState s, Assembly dlcAsm)
    {
        if (AssemblyLoadContext.GetLoadContext(dlcAsm) is { } alc &&
            alc != AssemblyLoadContext.Default)
        {
            WeakReference<Assembly> asmRef = s.Asm;
            Action<AssemblyLoadContext> handler = _ => OnDlcUnloading(asmRef);
            alc.Unloading += handler;
            s.SubscribedAlc = new WeakReference<AssemblyLoadContext>(alc);
            s.UnloadHandler = handler;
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
                        s.CreateResearchManager = Expression.Lambda<Func<object>>(
                            Expression.Convert(Expression.New(ctor, Expression.Constant(null, typeof(XElement))), typeof(object))).Compile();
                        s.PatchedCount += PatchPrefix(s, mTryGet, nameof(Pre_TryGetResearchManagerForCampaign));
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
                var helper = new CreatureHelper(creatureType, pRg);
                s.UpdateCreature = helper.Update;
                s.PatchedCount += PatchPrefix(s, mUpd, nameof(Pre_CreatureResourceGenerator_Update));
            }
        }
        catch (Exception ex) { BaroTurboPlugin.LogWarning($"HomeAndHarborOpt (CreatureGenerator) bind failed: {ex.Message}"); }

        if (s.PatchedCount == 0)
        {
            return;
        }

        EnsureAlcUnloadTracking(s, dlcAsm);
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
        FieldInfo? fEn = AccessTools.Field(ciType, "EnabledByDefault");
        FieldInfo? fRes = AccessTools.Field(ciType, "ResourceIdentifier");
        FieldInfo? fOut = AccessTools.Field(ciType, "OutputResource");
        FieldInfo? fCons = AccessTools.Field(ciType, "ConsumedItems");
        FieldInfo? fProd = AccessTools.Field(ciType, "ProducedItems");
        FieldInfo? fReq = AccessTools.Field(ciType, "Requirements");
        MethodInfo? mIdEq = typeof(Identifier).GetMethod(nameof(Identifier.Equals), new[] { typeof(Identifier) });
        MethodInfo? mIdHash = typeof(Identifier).GetMethod(nameof(Identifier.GetHashCode), Type.EmptyTypes);
        if (vanillaCache == null || mGetHash == null ||
            fEn == null || fRes == null || fOut == null || fCons == null || fProd == null || fReq == null ||
            mIdEq == null || mIdHash == null)
        {
            return 0;
        }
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

        if (!IsStructImmutableArray(fCons.FieldType) ||
            !IsStructImmutableArray(fProd.FieldType) ||
            !IsStructImmutableArray(fReq.FieldType))
        {
            BaroTurboPlugin.LogWarning($"HomeAndHarborOpt (ConvertedItem): unexpected array field type on {ciType.FullName}.");
            return 0;
        }

        Type eqComparerType = typeof(EqualityComparer<>).MakeGenericType(ciType);
        FieldInfo? fComparer = cacheType.GetField("_comparer", BindingFlags.Instance | BindingFlags.NonPublic);
        MethodInfo? mClear = cacheType.GetMethod("Clear", Type.EmptyTypes);
        if (fComparer == null || fComparer.IsInitOnly || !fComparer.FieldType.IsAssignableFrom(eqComparerType) || mClear == null)
        {
            BaroTurboPlugin.LogWarning($"HomeAndHarborOpt (ConvertedItem): incompatible HashCache internals on {cacheType.FullName}.");
            return 0;
        }

        Type funcEqType = typeof(Func<,,>).MakeGenericType(ciType, ciType, typeof(bool));
        Type funcHcType = typeof(Func<,>).MakeGenericType(ciType, typeof(int));
        MethodInfo? mCreate = eqComparerType.GetMethod(
            nameof(EqualityComparer<int>.Create),
            BindingFlags.Public | BindingFlags.Static,
            null,
            new[] { funcEqType, funcHcType },
            null);
        if (mCreate == null)
        {
            BaroTurboPlugin.LogWarning($"HomeAndHarborOpt (ConvertedItem): EqualityComparer.Create unavailable for {ciType.FullName}.");
            return 0;
        }

        ParameterExpression pX = Expression.Parameter(ciType, "x");
        ParameterExpression pY = Expression.Parameter(ciType, "y");
        LabelTarget retLabel = Expression.Label(typeof(bool), "ret");
        Expression eqBody = Expression.Block(
            Expression.IfThen(
                Expression.NotEqual(Expression.Field(pX, fEn), Expression.Field(pY, fEn)),
                Expression.Return(retLabel, Expression.Constant(false))),
            Expression.IfThen(
                Expression.Not(Expression.Call(Expression.Field(pX, fRes), mIdEq, Expression.Field(pY, fRes))),
                Expression.Return(retLabel, Expression.Constant(false))),
            Expression.IfThen(
                Expression.Not(Expression.Call(Expression.Field(pX, fOut), mIdEq, Expression.Field(pY, fOut))),
                Expression.Return(retLabel, Expression.Constant(false))),
            BuildArrEqCheck(Expression.Field(pX, fCons), Expression.Field(pY, fCons), fCons.FieldType, retLabel),
            BuildArrEqCheck(Expression.Field(pX, fProd), Expression.Field(pY, fProd), fProd.FieldType, retLabel),
            BuildArrEqCheck(Expression.Field(pX, fReq), Expression.Field(pY, fReq), fReq.FieldType, retLabel),
            Expression.Label(retLabel, Expression.Constant(true)));
        Delegate eqDel = Expression.Lambda(funcEqType, eqBody, pX, pY).Compile();

        ParameterExpression pObj = Expression.Parameter(ciType, "obj");
        ParameterExpression vH = Expression.Variable(typeof(int), "h");
        Expression hcBody = Expression.Block(
            new[] { vH },
            Expression.Assign(vH, Expression.Constant(17)),
            Expression.Assign(
                vH,
                Expression.Add(
                    Expression.Multiply(vH, Expression.Constant(31)),
                    Expression.Call(Expression.Field(pObj, fRes), mIdHash))),
            Expression.Assign(
                vH,
                Expression.Add(
                    Expression.Multiply(vH, Expression.Constant(31)),
                    Expression.Call(Expression.Field(pObj, fOut), mIdHash))),
            Expression.Assign(
                vH,
                Expression.Add(
                    Expression.Multiply(vH, Expression.Constant(31)),
                    Expression.Condition(Expression.Field(pObj, fEn), Expression.Constant(1), Expression.Constant(0)))),
            BuildArrHashStmt(vH, Expression.Field(pObj, fCons), fCons.FieldType),
            BuildArrHashStmt(vH, Expression.Field(pObj, fProd), fProd.FieldType),
            BuildArrHashStmt(vH, Expression.Field(pObj, fReq), fReq.FieldType),
            vH);
        Delegate hcDel = Expression.Lambda(funcHcType, hcBody, pObj).Compile();

        object comparer = mCreate.Invoke(null, new object[] { eqDel, hcDel })!;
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

    private static Expression BuildArrEqCheck(Expression aExpr, Expression bExpr, Type arrType, LabelTarget retLabel)
    {
        Type elemType = arrType.GetGenericArguments()[0];
        PropertyInfo pIsDef = arrType.GetProperty("IsDefault") ?? throw new MissingMemberException(arrType.FullName, "IsDefault");
        PropertyInfo pLen = arrType.GetProperty("Length") ?? throw new MissingMemberException(arrType.FullName, "Length");
        MethodInfo mGetItem = arrType.GetMethod("get_Item", new[] { typeof(int) }) ?? throw new MissingMethodException(arrType.FullName, "get_Item");

        Type equatableType = typeof(IEquatable<>).MakeGenericType(elemType);
        MethodInfo? mElemEq = elemType.GetMethod("Equals", BindingFlags.Instance | BindingFlags.Public, null, new[] { elemType }, null)
            ?? (equatableType.IsAssignableFrom(elemType) ? equatableType.GetMethod("Equals", new[] { elemType }) : null);
        if (mElemEq == null)
        {
            throw new MissingMethodException(elemType.FullName, "Equals");
        }

        Type arrEqCompType = typeof(EqualityComparer<>).MakeGenericType(arrType);
        PropertyInfo pDefault = arrEqCompType.GetProperty("Default", BindingFlags.Public | BindingFlags.Static)!;
        MethodInfo mCompEq = arrEqCompType.GetMethod("Equals", new[] { arrType, arrType })!;

        ParameterExpression vA = Expression.Variable(arrType, "a");
        ParameterExpression vB = Expression.Variable(arrType, "b");
        ParameterExpression vDa = Expression.Variable(typeof(bool), "da");
        ParameterExpression vLen = Expression.Variable(typeof(int), "len");
        ParameterExpression vI = Expression.Variable(typeof(int), "i");
        LabelTarget doneLabel = Expression.Label("arrEqDone");
        LabelTarget loopBreak = Expression.Label("arrEqBreak");

        return Expression.Block(
            new[] { vA, vB, vDa, vLen, vI },
            Expression.Assign(vA, aExpr),
            Expression.Assign(vB, bExpr),
            Expression.IfThen(
                Expression.Call(Expression.Property(null, pDefault), mCompEq, vA, vB),
                Expression.Goto(doneLabel)),
            Expression.Assign(vDa, Expression.Property(vA, pIsDef)),
            Expression.IfThen(
                Expression.NotEqual(vDa, Expression.Property(vB, pIsDef)),
                Expression.Return(retLabel, Expression.Constant(false))),
            Expression.IfThen(vDa, Expression.Goto(doneLabel)),
            Expression.Assign(vLen, Expression.Property(vA, pLen)),
            Expression.IfThen(
                Expression.NotEqual(vLen, Expression.Property(vB, pLen)),
                Expression.Return(retLabel, Expression.Constant(false))),
            Expression.Assign(vI, Expression.Constant(0)),
            Expression.Loop(
                Expression.Block(
                    Expression.IfThen(Expression.GreaterThanOrEqual(vI, vLen), Expression.Break(loopBreak)),
                    Expression.IfThen(
                        Expression.Not(
                            Expression.Call(
                                Expression.Call(vA, mGetItem, vI),
                                mElemEq,
                                Expression.Call(vB, mGetItem, vI))),
                        Expression.Return(retLabel, Expression.Constant(false))),
                    Expression.PreIncrementAssign(vI)),
                loopBreak),
            Expression.Label(doneLabel));
    }

    private static Expression BuildArrHashStmt(ParameterExpression vH, Expression arrExpr, Type arrType)
    {
        Type elemType = arrType.GetGenericArguments()[0];
        PropertyInfo pIsDef = arrType.GetProperty("IsDefault") ?? throw new MissingMemberException(arrType.FullName, "IsDefault");
        PropertyInfo pLen = arrType.GetProperty("Length") ?? throw new MissingMemberException(arrType.FullName, "Length");
        MethodInfo mGetItem = arrType.GetMethod("get_Item", new[] { typeof(int) }) ?? throw new MissingMethodException(arrType.FullName, "get_Item");
        MethodInfo mElemHash = elemType.GetMethod("GetHashCode", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null)
            ?? throw new MissingMethodException(elemType.FullName, "GetHashCode");

        ParameterExpression vArr = Expression.Variable(arrType, "arr");
        ParameterExpression vLen = Expression.Variable(typeof(int), "len");
        ParameterExpression vI = Expression.Variable(typeof(int), "i");
        LabelTarget loopBreak = Expression.Label("arrHashBreak");

        return Expression.Block(
            new[] { vArr, vLen, vI },
            Expression.Assign(vArr, arrExpr),
            Expression.IfThen(
                Expression.Not(Expression.Property(vArr, pIsDef)),
                Expression.Block(
                    Expression.Assign(vLen, Expression.Property(vArr, pLen)),
                    Expression.Assign(vH, Expression.Add(Expression.Multiply(vH, Expression.Constant(31)), vLen)),
                    Expression.Assign(vI, Expression.Constant(0)),
                    Expression.Loop(
                        Expression.Block(
                            Expression.IfThen(Expression.GreaterThanOrEqual(vI, vLen), Expression.Break(loopBreak)),
                            Expression.Assign(
                                vH,
                                Expression.Add(
                                    Expression.Multiply(vH, Expression.Constant(31)),
                                    Expression.Call(Expression.Call(vArr, mGetItem, vI), mElemHash))),
                            Expression.PreIncrementAssign(vI)),
                        loopBreak))));
    }

    private static bool IsStructImmutableArray(Type t) =>
        t.IsGenericType &&
        t.GetGenericTypeDefinition() == typeof(System.Collections.Immutable.ImmutableArray<>) &&
        t.GetGenericArguments()[0].IsValueType;

    private static bool Pre_TryGetResearchManagerForCampaign(CampaignMode? __0, ref object? __1, ref bool __result)
    {
        if (__0 == null)
        {
            __1 = null;
            __result = false;
            return false;
        }
        if (state is { ResearchManagerType: { } rmType, CreateResearchManager: { } create } s &&
            s.Asm.TryGetTarget(out Assembly? dlcAsm))
        {
            ExtraFields extraFields = ExtraFieldExtensions.GetExtraFields(__0, dlcAsm);
            if (extraFields.TryGet<object>("ResearchManager", out object? existing) && rmType.IsInstanceOfType(existing))
            {
                __1 = existing;
                ResearchMgrFastHits++;
                __result = true;
                return false;
            }
            object created = create();
            extraFields.Set<object>("ResearchManager", created);
            __1 = created;
            __result = true;
            return false;
        }
        return true;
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
