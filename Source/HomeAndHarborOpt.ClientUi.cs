#if CLIENT
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq.Expressions;
using System.Reflection;
using System.Reflection.Emit;
using Barotrauma;
using HarmonyLib;

namespace BaroTurbo;

internal sealed partial class HomeAndHarborOpt
{
    private sealed record ClientUiBindings(
        Func<object?> GetUiInstance,
        Func<object, bool> GetUiIsOpen,
        Func<object, int> GetUiSelectedTab,
        Func<object, object?> GetUiOverview,
        Func<object, object?> GetUiResearchPts,
        Func<object, object?> GetOverviewParentUi,
        Action<object> CallUiUpdateIndicators,
        Action<object> CallOverviewRefresh,
        Func<object, object, (float Decrease, float Increase)>? ComputeResGen);

    private sealed class ResGenHelper<TRg, TPr, TCi, TIp, TRes, TResMgr, TItemRes, TPod, TPassive>
        where TRg : class
        where TRes : class
        where TResMgr : class
        where TItemRes : class
        where TPod : class
        where TPassive : class
    {
        private readonly Dictionary<ItemPrefab, float> scratch = new();
        private readonly Type? researchPointType;
        private readonly Func<object, TPod?> getUiPod;
        private readonly Func<TRes, IEnumerable<TRes>> findAllRes;
        private readonly Func<TPassive, Identifier, bool> pDisabledOnLoc;
        private readonly Func<TResMgr, TPassive, bool> pReqsMatch;
        private readonly Func<TPod, TResMgr?> getPodMgr = PropGet<TPod, TResMgr?>("ResourceManager");
        private readonly Func<TPod, List<TRg>> getPodRgs = FieldGet<TPod, List<TRg>>("ResourceGenerators");
        private readonly Func<TPod, bool> getPodOwned = PropGet<TPod, bool>("IsPlayerOwned");
        private readonly Func<Location, TPod> getPodForLoc =
            MethodCall<Func<Location, TPod>>(typeof(TPod), "GetPersistentOutpostData", typeof(Location));
        private readonly Func<TRes, Location> getResLoc = PropGet<TRes, Location>("Location");
        private readonly Func<TRes, Identifier> getResId = PropGet<TRes, Identifier>("Identifier");
        private readonly Func<TRes, TResMgr> getResMgr = FieldGet<TRes, TResMgr>("Manager");
        private readonly Func<TRes, float> getResAmt = PropGet<TRes, float>("Amount");
        private readonly Func<TRes, ImmutableArray<TPassive>> getResPassive =
            FieldGet<TRes, ImmutableArray<TPassive>>("passiveGenerations");
        private readonly Func<TResMgr, TPod> getMgrPod = FieldGet<TResMgr, TPod>("OutpostData");
        private readonly Func<TResMgr, Identifier, TRes?> getMgrRes =
            MethodCall<Func<TResMgr, Identifier, TRes?>>(typeof(TResMgr), "GetResource", typeof(Identifier));
        private readonly Func<TRg, bool> rgIsActive = PropGet<TRg, bool>("IsActive");
        private readonly Func<TRg, float> rgSkill = PropGet<TRg, float>("AssignedSkillLevel");
        private readonly Func<TRg, List<TPr>> rgProdList = FieldGet<TRg, List<TPr>>("ProducedResourcesList");
        private readonly Func<TRg, List<TCi>> rgConvList = FieldGet<TRg, List<TCi>>("ConvertedItemsList");
        private readonly Func<TRg, TPod, float> rgDiminish =
            MethodCall<Func<TRg, TPod, float>>(typeof(TRg), "GetDiminishingReturnMultiplier", typeof(TPod));
        private readonly Func<TRg, TCi, bool> rgConvEnabled =
            MethodCall<Func<TRg, TCi, bool>>(typeof(TRg), "IsConversionEnabled", typeof(TCi));
        private readonly Func<TPr, Identifier> prId = PropGet<TPr, Identifier>("Identifier");
        private readonly Func<TPr, float> prAmt = PropGet<TPr, float>("Amount");
        private readonly Func<TPr, Location, bool> prMatchesLoc =
            MethodCall<Func<TPr, Location, bool>>(typeof(TPr), "MatchesLocation", typeof(Location));
        private readonly Func<TPr, TResMgr?, bool, bool> prIsBelowMax =
            MethodCall<Func<TPr, TResMgr?, bool, bool>>(typeof(TPr), "IsBelowMaxItemCount", typeof(TResMgr), typeof(bool));
        private readonly Func<TPr, float, TResMgr, float> prScaled =
            MethodCall<Func<TPr, float, TResMgr, float>>(typeof(TPr), "GetScaledAmount", typeof(float), typeof(TResMgr));
        private readonly Func<TCi, Identifier> ciResId = FieldGet<TCi, Identifier>("ResourceIdentifier");
        private readonly Func<TCi, Identifier> ciOutRes = FieldGet<TCi, Identifier>("OutputResource");
        private readonly Func<TCi, ImmutableArray<TIp>> ciCons = FieldGet<TCi, ImmutableArray<TIp>>("ConsumedItems");
        private readonly Func<TCi, ImmutableArray<TIp>> ciProd = FieldGet<TCi, ImmutableArray<TIp>>("ProducedItems");
        private readonly Func<TCi, TItemRes?, bool> ciMeetsReq =
            MethodCall<Func<TCi, TItemRes?, bool>>(typeof(TCi), "MeetsRequirement", typeof(TItemRes));
        private readonly Func<TIp, Identifier> ipItem = PropGet<TIp, Identifier>("Item");
        private readonly Func<TIp, float, float> ipScaled =
            MethodCall<Func<TIp, float, float>>(typeof(TIp), "GetScaledAmount", typeof(float));
        private readonly Func<TItemRes, Identifier, float> irCount =
            MethodCall<Func<TItemRes, Identifier, float>>(typeof(TItemRes), "CountItems", typeof(Identifier));
        private readonly Func<Identifier, Identifier, IEnumerable<ItemPrefab>> resolvePrefab =
            MethodCall<Func<Identifier, Identifier, IEnumerable<ItemPrefab>>>(
                typeof(TItemRes), "ResolveItemPrefab", typeof(Identifier), typeof(Identifier));
        private readonly Func<TPassive, float> pProb = FieldGet<TPassive, float>("Probability");
        private readonly Func<TPassive, int> pInterval = FieldGet<TPassive, int>("Interval");
        private readonly Func<TPassive, float, float> pCalcGen =
            MethodCall<Func<TPassive, float, float>>(typeof(TPassive), "CalculateGeneration", typeof(float));

        public ResGenHelper(Type uiType, Type resUiType, Type reqType, Type? researchPtType)
        {
            researchPointType = researchPtType;
            getUiPod = FieldGet<object, TPod?>(uiType, "outpostData");
            findAllRes = MethodCall<Func<TRes, IEnumerable<TRes>>>(resUiType, "FindAllResources", typeof(TRes));

            ParameterExpression pP = Expression.Parameter(typeof(TPassive), "p");
            ParameterExpression pId = Expression.Parameter(typeof(Identifier), "id");
            ParameterExpression pMgr = Expression.Parameter(typeof(TResMgr), "mgr");

            FieldInfo fDis = AccessTools.Field(typeof(TPassive), "DisabledOnLocationTypes")!;
            pDisabledOnLoc = Expression.Lambda<Func<TPassive, Identifier, bool>>(
                Expression.Call(Expression.Field(pP, fDis), fDis.FieldType.GetMethod("Contains", new[] { typeof(Identifier) })!, pId),
                pP, pId).Compile();

            pReqsMatch = Expression.Lambda<Func<TResMgr, TPassive, bool>>(
                Expression.Call(
                    AccessTools.Method(reqType, "RequirementsMatch")!,
                    pMgr,
                    Expression.Field(pP, AccessTools.Field(typeof(TPassive), "Requirements")!),
                    Expression.Field(pP, AccessTools.Field(typeof(TPassive), "ConditionalComparison")!),
                    Expression.Constant("GetResourceGenerationForResource")),
                pMgr, pP).Compile();
        }

        public (float Decrease, float Increase) Compute(object ui, object mainResObj)
        {
            TRes mainRes = (TRes)mainResObj;
            Location mainLoc = getResLoc(mainRes);
            TResMgr mainMgr = getResMgr(mainRes);
            TPod mainPod = getMgrPod(mainMgr);
            List<TRg> rgs = getPodRgs(mainPod);
            TResMgr? uiMgr = getUiPod(ui) is { } up ? getPodMgr(up) : null;
            float dec = 0f;
            float inc = 0f;

            try
            {
                foreach (TRes resource in findAllRes(mainRes))
                {
                    Identifier resId = getResId(resource);
                    for (int i = 0; i < rgs.Count; i++)
                    {
                        TRg rg = rgs[i];
                        if (!rgIsActive(rg)) { continue; }
                        float skill = rgSkill(rg);

                        List<TPr> prs = rgProdList(rg);
                        for (int j = 0; j < prs.Count; j++)
                        {
                            TPr pr = prs[j];
                            if (prId(pr) != resId || !prMatchesLoc(pr, mainLoc) || !prIsBelowMax(pr, mainMgr, true)) { continue; }
                            float val = prScaled(pr, skill, mainMgr) * rgDiminish(rg, mainPod);
                            if (val < 0f) { dec += MathF.Abs(val); }
                            else if (val > 0f) { inc += MathF.Abs(val); }
                        }

                        if (uiMgr == null) { continue; }
                        List<TCi> cis = rgConvList(rg);
                        for (int j = 0; j < cis.Count; j++)
                        {
                            TCi ci = cis[j];
                            bool matchIn = ciResId(ci) == resId;
                            bool matchOut = ciOutRes(ci) == resId;
                            if ((!matchIn && !matchOut) || !rgConvEnabled(rg, ci)) { continue; }
                            if (getMgrRes(uiMgr, ciResId(ci)) is not TItemRes ir ||
                                !HasConsumed(ir, ci, skill) ||
                                !ciMeetsReq(ci, ir))
                            {
                                continue;
                            }
                            if (matchIn) { dec += SumProd(ciCons(ci), skill); }
                            if (matchOut) { inc += SumProd(ciProd(ci), skill); }
                        }
                    }

                    if (researchPointType != null &&
                        researchPointType.IsInstanceOfType(resource) &&
                        GameMain.GameSession?.Map is { } map)
                    {
                        var locs = map.Locations;
                        for (int i = 0; i < locs.Count; i++)
                        {
                            if (locs[i] == mainLoc) { continue; }
                            TPod pod = getPodForLoc(locs[i]);
                            if (!getPodOwned(pod)) { continue; }
                            List<TRg> oRgs = getPodRgs(pod);
                            for (int j = 0; j < oRgs.Count; j++)
                            {
                                if (!rgIsActive(oRgs[j])) { continue; }
                                List<TPr> prs = rgProdList(oRgs[j]);
                                for (int k = 0; k < prs.Count; k++)
                                {
                                    if (prId(prs[k]) == resId) { inc += prAmt(prs[k]); }
                                }
                            }
                        }
                    }

                    ImmutableArray<TPassive> pArr = getResPassive(resource);
                    if (!pArr.IsDefault && pArr.Length > 0)
                    {
                        float cur = getResAmt(resource);
                        TResMgr rMgr = getResMgr(resource);
                        Identifier locTypeId = mainLoc.Type.Identifier;
                        for (int i = 0; i < pArr.Length; i++)
                        {
                            TPassive p = pArr[i];
                            if (pProb(p) < 1f || pDisabledOnLoc(p, locTypeId) || !pReqsMatch(rMgr, p)) { continue; }
                            float next = pCalcGen(p, cur);
                            float diff = next - cur;
                            if (diff > 0f) { inc += MathF.Abs(diff); }
                            else if (diff < 0f) { dec += MathF.Abs(diff); }
                            int iv = pInterval(p);
                            cur = iv > 1 ? next / iv : next;
                        }
                    }
                }
            }
            finally { scratch.Clear(); }
            return (dec, inc);
        }

        private bool HasConsumed(TItemRes ir, TCi ci, float skill)
        {
            scratch.Clear();
            ImmutableArray<TIp> cons = ciCons(ci);
            if (cons.IsDefault) { return true; }
            for (int i = 0; i < cons.Length; i++)
            {
                TIp ip = cons[i];
                Identifier itemId = ipItem(ip);
                if (itemId.IsEmpty) { return false; }
                float need = ipScaled(ip, skill);
                foreach (ItemPrefab prefab in resolvePrefab(itemId, Identifier.Empty))
                {
                    if (need <= 0f) { break; }
                    float used = scratch.TryGetValue(prefab, out float cur) ? cur : 0f;
                    float avail = Math.Min(irCount(ir, prefab.Identifier) - used, need);
                    if (avail <= 0f) { continue; }
                    scratch[prefab] = used + avail;
                    need -= avail;
                }
                if (need > 0f) { return false; }
            }
            return true;
        }

        private float SumProd(ImmutableArray<TIp> arr, float skill)
        {
            if (arr.IsDefault) { return 0f; }
            float sum = 0f;
            for (int i = 0; i < arr.Length; i++) { sum += ipScaled(arr[i], skill); }
            return sum;
        }
    }

    private static int BindClientUi(BoundState s, Assembly dlcAsm)
    {
        Type? uiType = dlcAsm.GetType("HomeAndHarbor.OutpostManagementUI");
        Type? ovType = dlcAsm.GetType("HomeAndHarbor.OutpostOverviewUI");
        Type? resUiType = dlcAsm.GetType("HomeAndHarbor.OutpostResourcesUI");
        Type? resType = dlcAsm.GetType("HomeAndHarbor.Resource");

        MethodInfo? mSetOpen = uiType != null ? AccessTools.Method(uiType, "SetOpen", new[] { typeof(bool) }) : null;
        MethodInfo? mGetResGen = uiType != null && resType != null
            ? AccessTools.Method(uiType, "GetResourceGenerationForResource", new[] { resType })
            : null;
        MethodInfo? mUpdInd = uiType != null ? AccessTools.Method(uiType, "UpdateResourceIndicatorVisibilities", Type.EmptyTypes) : null;
        MethodInfo? mSelectTab = uiType != null ? AccessTools.Method(uiType, "SelectTab") : null;
        MethodInfo? mOvRefresh = ovType != null ? AccessTools.Method(ovType, "Refresh", Type.EmptyTypes) : null;
        MethodInfo? mResUiUpd = resUiType != null ? AccessTools.Method(resUiType, "UpdateUI", new[] { typeof(float).MakeByRefType() }) : null;
        MethodInfo? mClientUpdRes = s.ResearchManagerType != null ? AccessTools.Method(s.ResearchManagerType, "ClientUpdateResearch") : null;
        MethodInfo? mAddResPts = s.ResearchManagerType != null ? AccessTools.Method(s.ResearchManagerType, "AddResearchPoints", new[] { typeof(int) }) : null;

        bool okSetOpen = ThirdPartyModFingerprintGuard.VerifyCSharpMethod("HomeAndHarbor::OutpostManagementUI.SetOpen", mSetOpen);
        bool okResGen = ThirdPartyModFingerprintGuard.VerifyCSharpMethod("HomeAndHarbor::OutpostManagementUI.GetResourceGenerationForResource", mGetResGen);
        bool okUpdInd = ThirdPartyModFingerprintGuard.VerifyCSharpMethod("HomeAndHarbor::OutpostManagementUI.UpdateResourceIndicatorVisibilities", mUpdInd);
        bool okSelectTab = ThirdPartyModFingerprintGuard.VerifyCSharpMethod("HomeAndHarbor::OutpostManagementUI.SelectTab", mSelectTab);
        bool okOvRefresh = ThirdPartyModFingerprintGuard.VerifyCSharpMethod("HomeAndHarbor::OutpostOverviewUI.Refresh", mOvRefresh);
        bool okResUiUpd = ThirdPartyModFingerprintGuard.VerifyCSharpMethod("HomeAndHarbor::OutpostResourcesUI.UpdateUI", mResUiUpd);
        bool okClientUpdRes = ThirdPartyModFingerprintGuard.VerifyCSharpMethod("HomeAndHarbor::ResearchManager.ClientUpdateResearch", mClientUpdRes);
        bool okAddResPts = ThirdPartyModFingerprintGuard.VerifyCSharpMethod("HomeAndHarbor::ResearchManager.AddResearchPoints", mAddResPts);

        bool canInd = okSetOpen && okUpdInd;
        bool canOverview = okSetOpen && okSelectTab && okOvRefresh;
        bool canResUiDefer = okResUiUpd && mResUiUpd != null;
        if (uiType == null || ovType == null || (!okResGen && !canInd && !canOverview && !canResUiDefer))
        {
            return 0;
        }

        Func<object, object, (float Decrease, float Increase)>? computeResGen = null;
        if (okResGen && resUiType != null && resType != null)
        {
            computeResGen = TryCreateResGenDelegate(dlcAsm, uiType, resUiType, resType);
        }

        bool canResGen = okResGen && computeResGen != null;
        if (!canResGen && !canInd && !canOverview && !canResUiDefer)
        {
            return 0;
        }

        s.Ui = new ClientUiBindings(
            StaticFieldGet<object?>(uiType, "Instance"),
            FieldGet<object, bool>(uiType, "isOpen"),
            FieldGet<object, int>(uiType, "selectedTab"),
            FieldGet<object, object?>(uiType, "outpostOverviewUI"),
            FieldGet<object, object?>(uiType, "researchPointsResource"),
            FieldGet<object, object?>(ovType, "outpostUi"),
            MethodCall<Action<object>>(uiType, "UpdateResourceIndicatorVisibilities"),
            MethodCall<Action<object>>(ovType, "Refresh"),
            computeResGen);

        int count = 0;
        if (canResGen)
        {
            count += BindResGenFastPath(s, mGetResGen, okSetOpen && okClientUpdRes && okAddResPts, mClientUpdRes, mAddResPts);
        }
        count += BindOffscreenUiSkips(s, canInd, canOverview, okSetOpen, mUpdInd, mOvRefresh, mSelectTab, mSetOpen);
        if (canResUiDefer)
        {
            count += BindResourcesUiDefer(s, mResUiUpd!);
        }
        return count;
    }

    private static Func<object, object, (float Decrease, float Increase)>? TryCreateResGenDelegate(
        Assembly dlcAsm, Type uiType, Type resUiType, Type resType)
    {
        try
        {
            Type? podType = dlcAsm.GetType("HomeAndHarbor.PersistentOutpostData");
            Type? resMgrType = dlcAsm.GetType("HomeAndHarbor.ResourceManager");
            Type? rgType = dlcAsm.GetType("HomeAndHarbor.ResourceGenerator");
            Type? itemResType = dlcAsm.GetType("HomeAndHarbor.Resources.ItemResource");
            Type? passiveType = dlcAsm.GetType("HomeAndHarbor.PassiveGenerationParams");
            Type? reqType = dlcAsm.GetType("HomeAndHarbor.Requirement");
            Type? researchPtType = dlcAsm.GetType("HomeAndHarbor.Resources.ResearchPointResource");
            Type? prType = rgType?.GetNestedType("ProducedResource", BindingFlags.Public | BindingFlags.NonPublic);
            Type? ciType = rgType?.GetNestedType("ConvertedItem", BindingFlags.Public | BindingFlags.NonPublic);
            FieldInfo? fCons = ciType?.GetField("ConsumedItems");
            FieldInfo? fPassive = resType.GetField("passiveGenerations");
            if (podType == null || resMgrType == null || rgType == null ||
                prType == null || ciType == null || itemResType == null || passiveType == null || reqType == null ||
                fCons is not { FieldType: { IsGenericType: true } consType } ||
                consType.GetGenericTypeDefinition() != typeof(ImmutableArray<>) ||
                fPassive is not { FieldType: { IsGenericType: true } passType } ||
                passType.GetGenericTypeDefinition() != typeof(ImmutableArray<>))
            {
                return null;
            }

            Type ipType = consType.GetGenericArguments()[0];
            Type helperType = typeof(ResGenHelper<,,,,,,,,>).MakeGenericType(
                rgType, prType, ciType, ipType, resType, resMgrType, itemResType, podType, passiveType);
            object helper = Activator.CreateInstance(helperType, uiType, resUiType, reqType, researchPtType)!;
            return (Func<object, object, (float, float)>)Delegate.CreateDelegate(
                typeof(Func<object, object, (float, float)>), helper, helperType.GetMethod("Compute")!);
        }
        catch (Exception ex)
        {
            Exception root = ex is TargetInvocationException tie && tie.InnerException != null ? tie.InnerException : ex;
            BaroTurboPlugin.LogWarning($"HomeAndHarborOpt (ResGenHelper) bind failed: {root.GetType().Name}: {root.Message}");
            return null;
        }
    }

    private static int BindResGenFastPath(
        BoundState s,
        MethodInfo? mGetResGen,
        bool allowResearchCache,
        MethodInfo? mClientUpdRes,
        MethodInfo? mAddResPts)
    {
        int count = PatchPrefix(s, mGetResGen, nameof(Pre_GetResourceGenerationForResource));
        s.AllowResearchCache = allowResearchCache && count > 0;
        if (s.AllowResearchCache)
        {
            count += PatchPostfix(s, mClientUpdRes, nameof(Post_InvalidateResearchCache));
            count += PatchPostfix(s, mAddResPts, nameof(Post_InvalidateResearchCache));
        }
        return count;
    }

    private static int BindOffscreenUiSkips(
        BoundState s,
        bool canInd,
        bool canOverview,
        bool okSetOpen,
        MethodInfo? mUpdInd,
        MethodInfo? mOvRefresh,
        MethodInfo? mSelectTab,
        MethodInfo? mSetOpen)
    {
        int count = 0;
        if (canInd)
        {
            count += PatchPrefix(s, mUpdInd, nameof(Pre_UpdateResourceIndicatorVisibilities));
        }
        if (canOverview)
        {
            count += PatchPrefix(s, mOvRefresh, nameof(Pre_OutpostOverviewUI_Refresh));
            count += PatchPostfix(s, mSelectTab, nameof(Post_SelectTab));
        }
        if (okSetOpen && (s.AllowResearchCache || canInd || canOverview))
        {
            count += PatchPostfix(s, mSetOpen, nameof(Post_SetOpen));
        }
        return count;
    }

    private static int BindResourcesUiDefer(BoundState s, MethodInfo mResUiUpd)
    {
        s.DlcHarmony.Patch(
            mResUiUpd,
            prefix: new HarmonyMethod(typeof(HomeAndHarborOpt), nameof(Pre_OutpostResourcesUI_UpdateUI)) { priority = Priority.Last },
            postfix: new HarmonyMethod(typeof(HomeAndHarborOpt), nameof(Post_OutpostResourcesUI_UpdateUI)),
            transpiler: new HarmonyMethod(typeof(HomeAndHarborOpt), nameof(Transpile_OutpostResourcesUI_UpdateUI)));
        return 1;
    }

    private static bool Pre_GetResourceGenerationForResource(
        object __instance, object mainResource, ref (float Decrease, float Increase) __result)
    {
        if (state is not { Ui: { ComputeResGen: { } compute } ui } s) { return true; }
        bool isResearchNotif = s.AllowResearchCache &&
            !ui.GetUiIsOpen(__instance) &&
            ReferenceEquals(mainResource, ui.GetUiResearchPts(__instance));
        if (isResearchNotif &&
            s.ResearchCacheUi != null &&
            s.ResearchCacheUi.TryGetTarget(out object? cachedUi) &&
            ReferenceEquals(cachedUi, __instance) &&
            Timing.TotalTime < s.ResearchCacheNextTime)
        {
            __result = s.CachedResearchGen;
            OffscreenUiSkips++;
            return false;
        }

        __result = compute(__instance, mainResource);
        if (isResearchNotif)
        {
            s.CachedResearchGen = __result;
            s.ResearchCacheUi = new WeakReference<object>(__instance);
            s.ResearchCacheNextTime = Timing.TotalTime + 0.5;
        }
        ResGenFastHits++;
        return false;
    }

    private static bool Pre_UpdateResourceIndicatorVisibilities(object __instance)
    {
        if (state is not { Ui: { } ui } s) { return true; }
        if (!ui.GetUiIsOpen(__instance))
        {
            s.IndicatorsDirty = true;
            OffscreenUiSkips++;
            return false;
        }
        s.IndicatorsDirty = false;
        return true;
    }

    private static void Post_InvalidateResearchCache()
    {
        if (state is { } s) { s.ResearchCacheNextTime = 0.0; }
    }

    private static bool Pre_OutpostResourcesUI_UpdateUI()
    {
        if (state is not { Ui: { } ui }) { return true; }
        if (ui.GetUiInstance() is not { } uiInst || !ui.GetUiIsOpen(uiInst))
        {
            OffscreenUiSkips++;
            return false;
        }
        return true;
    }

    private static void DeferListBoxRecalc(GUIComponent listBox)
    {
        if (listBox != null && state is { } s) { s.DeferredRecalcBoxes.Add(listBox); }
    }

    private static void Post_OutpostResourcesUI_UpdateUI()
    {
        if (state is not { } s || s.DeferredRecalcBoxes.Count == 0) { return; }
        foreach (GUIComponent box in s.DeferredRecalcBoxes) { box.ForceLayoutRecalculation(); }
        s.DeferredRecalcBoxes.Clear();
    }

    private static bool Pre_OutpostOverviewUI_Refresh(object __instance)
    {
        if (state is not { Ui: { } ui } s) { return true; }
        if (ui.GetOverviewParentUi(__instance) is { } parentUi &&
            (!ui.GetUiIsOpen(parentUi) || ui.GetUiSelectedTab(parentUi) != 0))
        {
            s.OverviewDirty = true;
            OffscreenUiSkips++;
            return false;
        }
        s.OverviewDirty = false;
        return true;
    }

    private static void Post_SelectTab(object __instance)
    {
        if (state is not { OverviewDirty: true, Ui: { } ui } s) { return; }
        if (ui.GetUiIsOpen(__instance) && ui.GetUiSelectedTab(__instance) == 0)
        {
            s.OverviewDirty = false;
            if (ui.GetUiOverview(__instance) is { } ov) { ui.CallOverviewRefresh(ov); }
        }
    }

    private static void Post_SetOpen(object __instance, bool isOpen)
    {
        if (!isOpen || state is not { Ui: { } ui } s) { return; }
        s.ResearchCacheNextTime = 0.0;
        if (s.IndicatorsDirty)
        {
            s.IndicatorsDirty = false;
            ui.CallUiUpdateIndicators(__instance);
        }
        if (s.OverviewDirty && ui.GetUiSelectedTab(__instance) == 0)
        {
            s.OverviewDirty = false;
            if (ui.GetUiOverview(__instance) is { } ov) { ui.CallOverviewRefresh(ov); }
        }
    }

    private static IEnumerable<CodeInstruction> Transpile_OutpostResourcesUI_UpdateUI(IEnumerable<CodeInstruction> instructions)
    {
        var list = new List<CodeInstruction>(instructions);
        MethodInfo? mForce = AccessTools.Method(typeof(GUIComponent), nameof(GUIComponent.ForceLayoutRecalculation), Type.EmptyTypes);
        MethodInfo? mDefer = AccessTools.Method(typeof(HomeAndHarborOpt), nameof(DeferListBoxRecalc), new[] { typeof(GUIComponent) });
        if (mForce == null || mDefer == null) { return list; }

        for (int i = 0; i < list.Count; i++)
        {
            if ((list[i].opcode == OpCodes.Callvirt || list[i].opcode == OpCodes.Call) &&
                ReferenceEquals(list[i].operand, mForce))
            {
                list[i].opcode = OpCodes.Call;
                list[i].operand = mDefer;
            }
        }
        return list;
    }

    private static int PatchPostfix(BoundState s, MethodInfo? target, string postfixName)
    {
        if (target == null) { return 0; }
        s.DlcHarmony.Patch(target, postfix: new HarmonyMethod(typeof(HomeAndHarborOpt), postfixName));
        return 1;
    }

    private static Func<TResult> StaticFieldGet<TResult>(Type type, string name)
    {
        FieldInfo f = AccessTools.Field(type, name) ?? throw new MissingFieldException(type.FullName, name);
        return Expression.Lambda<Func<TResult>>(Conv(Expression.Field(null, f), typeof(TResult))).Compile();
    }

    private static Func<TObj, TVal> PropGet<TObj, TVal>(string name) =>
        BindCall<Func<TObj, TVal>>(AccessTools.PropertyGetter(typeof(TObj), name) ?? throw new MissingMethodException(typeof(TObj).FullName, $"get_{name}"));
}
#endif
