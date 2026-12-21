#if CLIENT
using System;
using System.Collections;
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
        Func<object, object?> GetUiOverview,
        Func<object, object?> GetUiResearchPts,
        Action<object> CallUiUpdateIndicators,
        Action<object> CallOverviewRefresh,
        Func<object, object, (float Decrease, float Increase)>? ComputeResGen);

    private readonly struct ImmArrReader
    {
        public readonly Func<object, int> LenOrNegOne;
        public readonly Func<object, int, object> GetItem;

        public ImmArrReader(Type arrType)
        {
            PropertyInfo pIsDef = AccessTools.Property(arrType, "IsDefault")
                ?? throw new MissingMemberException(arrType.FullName, "IsDefault");
            PropertyInfo pLen = AccessTools.Property(arrType, "Length")
                ?? throw new MissingMemberException(arrType.FullName, "Length");
            MethodInfo mGet = AccessTools.Method(arrType, "get_Item", new[] { typeof(int) })
                ?? throw new MissingMethodException(arrType.FullName, "get_Item");

            ParameterExpression pArr = Expression.Parameter(typeof(object), "a");
            ParameterExpression vArr = Expression.Variable(arrType, "arr");
            LenOrNegOne = Expression.Lambda<Func<object, int>>(
                Expression.Block(
                    new[] { vArr },
                    Expression.Assign(vArr, Expression.Convert(pArr, arrType)),
                    Expression.Condition(
                        Expression.Property(vArr, pIsDef),
                        Expression.Constant(-1),
                        Expression.Property(vArr, pLen))),
                pArr).Compile();

            ParameterExpression pIdx = Expression.Parameter(typeof(int), "i");
            GetItem = Expression.Lambda<Func<object, int, object>>(
                Conv(Expression.Call(Expression.Convert(pArr, arrType), mGet, pIdx), typeof(object)),
                pArr, pIdx).Compile();
        }
    }

    private sealed class ResGenHelper
    {
        private readonly Dictionary<ItemPrefab, float> scratch = new();
        private readonly Type? researchPointType;
        private readonly Type itemResType;
        private readonly ImmArrReader ipArr;
        private readonly ImmArrReader passiveArr;
        private readonly Func<object, object?> getUiPod;
        private readonly Func<object, IEnumerable> findAllRes;
        private readonly Func<object, Identifier, bool> pDisabledOnLoc;
        private readonly Func<object, object, bool> pReqsMatch;
        private readonly Func<object, object?> getPodMgr;
        private readonly Func<object, IList> getPodRgs;
        private readonly Func<object, bool> getPodOwned;
        private readonly Func<Location, object> getPodForLoc;
        private readonly Func<object, Location> getResLoc;
        private readonly Func<object, Identifier> getResId;
        private readonly Func<object, object> getResMgr;
        private readonly Func<object, float> getResAmt;
        private readonly Func<object, object> getResPassive;
        private readonly Func<object, object> getMgrPod;
        private readonly Func<object, Identifier, object?> getMgrRes;
        private readonly Func<object, bool> rgIsActive;
        private readonly Func<object, float> rgSkill;
        private readonly Func<object, IList> rgProdList;
        private readonly Func<object, IList> rgConvList;
        private readonly Func<object, object, float> rgDiminish;
        private readonly Func<object, object, bool> rgConvEnabled;
        private readonly Func<object, Identifier> prId;
        private readonly Func<object, float> prAmt;
        private readonly Func<object, Location, bool> prMatchesLoc;
        private readonly Func<object, object?, bool, bool> prIsBelowMax;
        private readonly Func<object, float, object, float> prScaled;
        private readonly Func<object, Identifier> ciResId;
        private readonly Func<object, Identifier> ciOutRes;
        private readonly Func<object, object> ciCons;
        private readonly Func<object, object> ciProd;
        private readonly Func<object, object?, bool> ciMeetsReq;
        private readonly Func<object, Identifier> ipItem;
        private readonly Func<object, float, float> ipScaled;
        private readonly Func<object, Identifier, float> irCount;
        private readonly Func<Identifier, Identifier, IEnumerable<ItemPrefab>> resolvePrefab;
        private readonly Func<object, float> pProb;
        private readonly Func<object, int> pInterval;
        private readonly Func<object, float, float> pCalcGen;

        public ResGenHelper(
            Type uiType,
            Type resUiType,
            Type reqType,
            Type? researchPtType,
            Type podType,
            Type resMgrType,
            Type rgType,
            Type prType,
            Type ciType,
            Type ipType,
            Type resType,
            Type itemResType,
            Type passiveType,
            Type ipArrType,
            Type passiveArrType)
        {
            researchPointType = researchPtType;
            this.itemResType = itemResType;
            ipArr = new ImmArrReader(ipArrType);
            passiveArr = new ImmArrReader(passiveArrType);

            getUiPod = FieldGet<object, object?>(uiType, "outpostData");
            findAllRes = MethodCall<Func<object, IEnumerable>>(resUiType, "FindAllResources", resType);
            getPodMgr = PropGet<object, object?>(podType, "ResourceManager");
            getPodRgs = FieldGet<object, IList>(podType, "ResourceGenerators");
            getPodOwned = PropGet<object, bool>(podType, "IsPlayerOwned");
            getPodForLoc = MethodCall<Func<Location, object>>(podType, "GetPersistentOutpostData", typeof(Location));
            getResLoc = PropGet<object, Location>(resType, "Location");
            getResId = PropGet<object, Identifier>(resType, "Identifier");
            getResMgr = FieldGet<object, object>(resType, "Manager");
            getResAmt = PropGet<object, float>(resType, "Amount");
            getResPassive = FieldGet<object, object>(resType, "passiveGenerations");
            getMgrPod = FieldGet<object, object>(resMgrType, "OutpostData");
            getMgrRes = MethodCall<Func<object, Identifier, object?>>(resMgrType, "GetResource", typeof(Identifier));
            rgIsActive = PropGet<object, bool>(rgType, "IsActive");
            rgSkill = PropGet<object, float>(rgType, "AssignedSkillLevel");
            rgProdList = FieldGet<object, IList>(rgType, "ProducedResourcesList");
            rgConvList = FieldGet<object, IList>(rgType, "ConvertedItemsList");
            rgDiminish = MethodCall<Func<object, object, float>>(rgType, "GetDiminishingReturnMultiplier", podType);
            rgConvEnabled = MethodCall<Func<object, object, bool>>(rgType, "IsConversionEnabled", ciType);
            prId = PropGet<object, Identifier>(prType, "Identifier");
            prAmt = PropGet<object, float>(prType, "Amount");
            prMatchesLoc = MethodCall<Func<object, Location, bool>>(prType, "MatchesLocation", typeof(Location));
            prIsBelowMax = MethodCall<Func<object, object?, bool, bool>>(prType, "IsBelowMaxItemCount", resMgrType, typeof(bool));
            prScaled = MethodCall<Func<object, float, object, float>>(prType, "GetScaledAmount", typeof(float), resMgrType);
            ciResId = FieldGet<object, Identifier>(ciType, "ResourceIdentifier");
            ciOutRes = FieldGet<object, Identifier>(ciType, "OutputResource");
            ciCons = FieldGet<object, object>(ciType, "ConsumedItems");
            ciProd = FieldGet<object, object>(ciType, "ProducedItems");
            ciMeetsReq = MethodCall<Func<object, object?, bool>>(ciType, "MeetsRequirement", itemResType);
            ipItem = PropGet<object, Identifier>(ipType, "Item");
            ipScaled = MethodCall<Func<object, float, float>>(ipType, "GetScaledAmount", typeof(float));
            irCount = MethodCall<Func<object, Identifier, float>>(itemResType, "CountItems", typeof(Identifier));
            resolvePrefab = MethodCall<Func<Identifier, Identifier, IEnumerable<ItemPrefab>>>(
                itemResType, "ResolveItemPrefab", typeof(Identifier), typeof(Identifier));
            pProb = FieldGet<object, float>(passiveType, "Probability");
            pInterval = FieldGet<object, int>(passiveType, "Interval");
            pCalcGen = MethodCall<Func<object, float, float>>(passiveType, "CalculateGeneration", typeof(float));

            ParameterExpression pP = Expression.Parameter(typeof(object), "p");
            ParameterExpression pId = Expression.Parameter(typeof(Identifier), "id");
            ParameterExpression pMgr = Expression.Parameter(typeof(object), "mgr");

            FieldInfo fDis = AccessTools.Field(passiveType, "DisabledOnLocationTypes")!;
            pDisabledOnLoc = Expression.Lambda<Func<object, Identifier, bool>>(
                Expression.Call(
                    Expression.Field(Conv(pP, passiveType), fDis),
                    fDis.FieldType.GetMethod("Contains", new[] { typeof(Identifier) })!,
                    pId),
                pP, pId).Compile();

            pReqsMatch = Expression.Lambda<Func<object, object, bool>>(
                Expression.Call(
                    AccessTools.Method(reqType, "RequirementsMatch")!,
                    Conv(pMgr, resMgrType),
                    Expression.Field(Conv(pP, passiveType), AccessTools.Field(passiveType, "Requirements")!),
                    Expression.Field(Conv(pP, passiveType), AccessTools.Field(passiveType, "ConditionalComparison")!),
                    Expression.Constant("GetResourceGenerationForResource")),
                pMgr, pP).Compile();
        }

        public (float Decrease, float Increase) Compute(object ui, object mainRes)
        {
            Location mainLoc = getResLoc(mainRes);
            object mainMgr = getResMgr(mainRes);
            object mainPod = getMgrPod(mainMgr);
            IList rgs = getPodRgs(mainPod);
            object? uiMgr = getUiPod(ui) is { } up ? getPodMgr(up) : null;
            float dec = 0f;
            float inc = 0f;

            try
            {
                foreach (object? resource in findAllRes(mainRes))
                {
                    if (resource == null) { continue; }
                    Identifier resId = getResId(resource);
                    for (int i = 0; i < rgs.Count; i++)
                    {
                        object? rg = rgs[i];
                        if (rg == null || !rgIsActive(rg)) { continue; }
                        float skill = rgSkill(rg);

                        IList prs = rgProdList(rg);
                        for (int j = 0; j < prs.Count; j++)
                        {
                            object? pr = prs[j];
                            if (pr == null || prId(pr) != resId || !prMatchesLoc(pr, mainLoc) || !prIsBelowMax(pr, mainMgr, true)) { continue; }
                            float val = prScaled(pr, skill, mainMgr) * rgDiminish(rg, mainPod);
                            if (val < 0f) { dec += MathF.Abs(val); }
                            else if (val > 0f) { inc += MathF.Abs(val); }
                        }

                        if (uiMgr == null) { continue; }
                        IList cis = rgConvList(rg);
                        for (int j = 0; j < cis.Count; j++)
                        {
                            object? ci = cis[j];
                            if (ci == null) { continue; }
                            bool matchIn = ciResId(ci) == resId;
                            bool matchOut = ciOutRes(ci) == resId;
                            if ((!matchIn && !matchOut) || !rgConvEnabled(rg, ci)) { continue; }
                            object? resObj = getMgrRes(uiMgr, ciResId(ci));
                            if (resObj == null ||
                                !itemResType.IsInstanceOfType(resObj) ||
                                !HasConsumed(resObj, ci, skill) ||
                                !ciMeetsReq(ci, resObj))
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
                            object pod = getPodForLoc(locs[i]);
                            if (!getPodOwned(pod)) { continue; }
                            IList oRgs = getPodRgs(pod);
                            for (int j = 0; j < oRgs.Count; j++)
                            {
                                object? oRg = oRgs[j];
                                if (oRg == null || !rgIsActive(oRg)) { continue; }
                                IList prs = rgProdList(oRg);
                                for (int k = 0; k < prs.Count; k++)
                                {
                                    object? pr = prs[k];
                                    if (pr != null && prId(pr) == resId) { inc += prAmt(pr); }
                                }
                            }
                        }
                    }

                    object pArr = getResPassive(resource);
                    int pLen = passiveArr.LenOrNegOne(pArr);
                    if (pLen > 0)
                    {
                        float cur = getResAmt(resource);
                        object rMgr = getResMgr(resource);
                        Identifier locTypeId = mainLoc.Type.Identifier;
                        for (int i = 0; i < pLen; i++)
                        {
                            object p = passiveArr.GetItem(pArr, i);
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

        private bool HasConsumed(object ir, object ci, float skill)
        {
            scratch.Clear();
            object cons = ciCons(ci);
            int consLen = ipArr.LenOrNegOne(cons);
            if (consLen < 0) { return true; }
            for (int i = 0; i < consLen; i++)
            {
                object ip = ipArr.GetItem(cons, i);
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

        private float SumProd(object arr, float skill)
        {
            int len = ipArr.LenOrNegOne(arr);
            if (len <= 0) { return 0f; }
            float sum = 0f;
            for (int i = 0; i < len; i++) { sum += ipScaled(ipArr.GetItem(arr, i), skill); }
            return sum;
        }
    }

    private static int BindClientUi(BoundState s, Assembly dlcAsm)
    {
        Type? uiType = dlcAsm.GetType("HomeAndHarbor.OutpostManagementUI");
        Type? ovType = dlcAsm.GetType("HomeAndHarbor.OutpostOverviewUI");
        Type? resUiType = dlcAsm.GetType("HomeAndHarbor.OutpostResourcesUI");
        Type? resType = dlcAsm.GetType("HomeAndHarbor.Resource");
        Type? rmType = dlcAsm.GetType("HomeAndHarbor.ResearchManager");

        MethodInfo? mSetOpen = uiType != null ? AccessTools.Method(uiType, "SetOpen", new[] { typeof(bool) }) : null;
        MethodInfo? mGetResGen = uiType != null && resType != null
            ? AccessTools.Method(uiType, "GetResourceGenerationForResource", new[] { resType })
            : null;
        MethodInfo? mUpdInd = uiType != null ? AccessTools.Method(uiType, "UpdateResourceIndicatorVisibilities", Type.EmptyTypes) : null;
        MethodInfo? mResUiUpd = resUiType != null ? AccessTools.Method(resUiType, "UpdateUI", new[] { typeof(float).MakeByRefType() }) : null;
        MethodInfo? mClientUpdRes = rmType != null ? AccessTools.Method(rmType, "ClientUpdateResearch") : null;
        MethodInfo? mAddResPts = rmType != null ? AccessTools.Method(rmType, "AddResearchPoints", new[] { typeof(int) }) : null;

        bool okSetOpen = ThirdPartyModFingerprintGuard.VerifyCSharpMethod("HomeAndHarbor::OutpostManagementUI.SetOpen", mSetOpen);
        bool okResGen = ThirdPartyModFingerprintGuard.VerifyCSharpMethod("HomeAndHarbor::OutpostManagementUI.GetResourceGenerationForResource", mGetResGen);
        bool okUpdInd = ThirdPartyModFingerprintGuard.VerifyCSharpMethod("HomeAndHarbor::OutpostManagementUI.UpdateResourceIndicatorVisibilities", mUpdInd);
        bool okResUiUpd = ThirdPartyModFingerprintGuard.VerifyCSharpMethod("HomeAndHarbor::OutpostResourcesUI.UpdateUI", mResUiUpd);
        bool okClientUpdRes = ThirdPartyModFingerprintGuard.VerifyCSharpMethod("HomeAndHarbor::ResearchManager.ClientUpdateResearch", mClientUpdRes);
        bool okAddResPts = ThirdPartyModFingerprintGuard.VerifyCSharpMethod("HomeAndHarbor::ResearchManager.AddResearchPoints", mAddResPts);

        bool canInd = okSetOpen && okUpdInd;
        bool canResUiDefer = okResUiUpd && mResUiUpd != null;
        if (uiType == null || ovType == null || (!okResGen && !canInd && !canResUiDefer))
        {
            return 0;
        }

        Func<object, object, (float Decrease, float Increase)>? computeResGen = null;
        if (okResGen && resUiType != null && resType != null)
        {
            computeResGen = TryCreateResGenDelegate(dlcAsm, uiType, resUiType, resType);
        }

        bool canResGen = okResGen && computeResGen != null;
        if (!canResGen && !canInd && !canResUiDefer)
        {
            return 0;
        }

        s.Ui = new ClientUiBindings(
            StaticFieldGet<object?>(uiType, "Instance"),
            FieldGet<object, bool>(uiType, "isOpen"),
            FieldGet<object, object?>(uiType, "outpostOverviewUI"),
            FieldGet<object, object?>(uiType, "researchPointsResource"),
            MethodCall<Action<object>>(uiType, "UpdateResourceIndicatorVisibilities"),
            MethodCall<Action<object>>(ovType, "Refresh"),
            computeResGen);

        int count = 0;
        if (canResGen)
        {
            count += BindResGenFastPath(s, mGetResGen, okSetOpen && okClientUpdRes && okAddResPts, mClientUpdRes, mAddResPts);
        }
        count += BindOffscreenUiSkips(s, canInd, okSetOpen, mUpdInd, mSetOpen);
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
            var helper = new ResGenHelper(
                uiType,
                resUiType,
                reqType,
                researchPtType,
                podType,
                resMgrType,
                rgType,
                prType,
                ciType,
                ipType,
                resType,
                itemResType,
                passiveType,
                consType,
                passType);
            return helper.Compute;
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
        bool okSetOpen,
        MethodInfo? mUpdInd,
        MethodInfo? mSetOpen)
    {
        int count = 0;
        if (canInd)
        {
            count += PatchPrefix(s, mUpdInd, nameof(Pre_UpdateResourceIndicatorVisibilities));
        }
        if (okSetOpen && (s.AllowResearchCache || canInd))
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

    private static void Post_SetOpen(object __instance, bool isOpen)
    {
        if (!isOpen || state is not { Ui: { } ui } s) { return; }
        s.ResearchCacheNextTime = 0.0;
        if (s.IndicatorsDirty)
        {
            s.IndicatorsDirty = false;
            ui.CallUiUpdateIndicators(__instance);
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

    private static Func<TObj, TVal> PropGet<TObj, TVal>(Type type, string name) =>
        BindCall<Func<TObj, TVal>>(
            AccessTools.PropertyGetter(type, name) ?? throw new MissingMethodException(type.FullName, $"get_{name}"));
}
#endif
