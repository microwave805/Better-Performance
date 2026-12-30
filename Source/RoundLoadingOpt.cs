using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;
using Barotrauma;
using HarmonyLib;

namespace BaroTurbo;

internal sealed class RoundLoadingOpt : ITurboModule
{
    private const BindingFlags AF = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "treatmentSuitability")]
    private static extern ref ImmutableDictionary<Identifier, float> ItemTreatmentSuitability(ItemPrefab prefab);
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_HasTreatments")]
    private static extern void SetHasTreatments(AfflictionPrefab prefab, bool value);
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_TreatmentSuitabilities")]
    private static extern void SetTreatmentSuitabilities(AfflictionPrefab prefab, ImmutableDictionary<Identifier, float> value);

    private static readonly HashSet<Identifier> preferredContainers = new();
    private static ItemPrefab? lastContainer;
    private static bool lastContainerPreferred;
    private static bool placingItems;
    private static bool itemSortReplaced;

    private static readonly HashSet<(UpgradeCategory Category, UpgradePrefab Prefab)> boughtUpgrades = new();
    private static bool checkingUpgrades;

    private static List<ItemPrefab>? treatingItems;

    // [Karto] Other threads open submarine files too and must not take these documents.
    [ThreadStatic]
    private static ConcurrentDictionary<string, XDocument>? moduleDocuments;

    private static bool patched;
    private static int patchedCount;

    internal static long SkippedContainerChecks;
    internal static long ParallelModuleReads;
    internal static long SkippedUpgradeChecks;
    internal static long RebuiltTreatmentLists;

    public string Name => "RoundLoadingOpt";
    public int PatchedCount => patchedCount;

    public void Apply(Harmony harmony)
    {
        if (patched) { return; }
        int count = 0;

        try
        {
            ApplyItemPlacing(harmony, ref count);
            ApplyOutpostModules(harmony, ref count);
            ApplyUpgradeChecks(harmony, ref count);
            ApplyTreatments(harmony, ref count);
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.LogWarning($"RoundLoadingOpt bind failed: {ex.Message}");
        }

        patchedCount = count;
        patched = count > 0;
    }

    public void OnUnpatched()
    {
        patched = false;
        patchedCount = 0;
        itemSortReplaced = false;
        EndItemPlacing();
        EndUpgradeChecks();
        treatingItems = null;
        moduleDocuments = null;
    }

    public void OnRoundBoundary()
    {
    }

    public void ResetCounters()
    {
        SkippedContainerChecks = 0;
        ParallelModuleReads = 0;
        SkippedUpgradeChecks = 0;
        RebuiltTreatmentLists = 0;
    }

    public string GetSummary()
    {
        return $"skipContainer={SkippedContainerChecks:N0}, parModules={ParallelModuleReads:N0}, skipUpgrade={SkippedUpgradeChecks:N0}, treatments={RebuiltTreatmentLists:N0}";
    }

    private static HarmonyMethod Own(string name) => new(typeof(RoundLoadingOpt), name);

    private static MethodInfo? FindLocalFunction(Type type, string name)
    {
        return type.GetMethods(AF | BindingFlags.DeclaredOnly).SingleOrDefault(m => m.Name.Contains($"g__{name}|", StringComparison.Ordinal));
    }

    private static void ApplyItemPlacing(Harmony harmony, ref int count)
    {
        MethodInfo? mPlace = AccessTools.Method(typeof(AutoItemPlacer), "CreateAndPlace");
        MethodInfo? mCanSpawnIn = FindLocalFunction(typeof(AutoItemPlacer), "CanSpawnIn");
        if (!PatchSafety.HasOnlyKnownPatches(mPlace, PatchAllow.LuaCs) || !PatchSafety.HasOnlyKnownPatches(mCanSpawnIn, PatchAllow.LuaCs)) { return; }

        itemSortReplaced = false;
        harmony.Patch(mPlace, transpiler: Own(nameof(Transpile_CreateAndPlace)), finalizer: Own(nameof(EndItemPlacing)));
        count++;
        if (!itemSortReplaced) { return; }

        harmony.Patch(mCanSpawnIn, prefix: Own(nameof(Pre_CanSpawnIn)));
        count++;
    }

    private static void ApplyOutpostModules(Harmony harmony, ref int count)
    {
        MethodInfo? mGetModules = AccessTools.Method(typeof(OutpostGenerator), "GetAvailableModules");
        MethodInfo? mOpenFile = AccessTools.Method(typeof(SubmarineInfo), nameof(SubmarineInfo.OpenFile), new[] { typeof(string), typeof(Exception).MakeByRefType() });
        if (!PatchSafety.HasOnlyKnownPatches(mGetModules, PatchAllow.LuaCs) || !PatchSafety.HasOnlyKnownPatches(mOpenFile, PatchAllow.LuaCs)) { return; }

        harmony.Patch(mOpenFile, prefix: Own(nameof(Pre_OpenFile)));
        harmony.Patch(mGetModules, prefix: Own(nameof(Pre_GetAvailableModules)), finalizer: Own(nameof(Final_GetAvailableModules)));
        count += 2;
    }

    private static void ApplyUpgradeChecks(Harmony harmony, ref int count)
    {
        MethodInfo? mCheck = AccessTools.Method(typeof(UpgradeManager), nameof(UpgradeManager.SanityCheckUpgrades));
        MethodInfo? mTryFix = FindLocalFunction(typeof(UpgradeManager), "TryFixUpgrade");
        if (!PatchSafety.HasOnlyKnownPatches(mCheck, PatchAllow.LuaCs) || !PatchSafety.HasOnlyKnownPatches(mTryFix, PatchAllow.LuaCs)) { return; }

        harmony.Patch(mTryFix, prefix: Own(nameof(Pre_TryFixUpgrade)));
        harmony.Patch(mCheck, prefix: Own(nameof(Pre_SanityCheckUpgrades)), finalizer: Own(nameof(EndUpgradeChecks)));
        count += 2;
    }

    private static void ApplyTreatments(Harmony harmony, ref int count)
    {
        MethodInfo? mLoadAll = AccessTools.Method(typeof(AfflictionPrefab), nameof(AfflictionPrefab.LoadAllEffectsAndTreatmentSuitabilities));
        MethodInfo? mRefresh = AccessTools.Method(typeof(AfflictionPrefab), "RefreshTreatmentSuitabilities");
        MethodInfo? mGetSuitability = AccessTools.Method(typeof(ItemPrefab), nameof(ItemPrefab.GetTreatmentSuitability));
        if (!PatchSafety.HasOnlyKnownPatches(mLoadAll, PatchAllow.LuaCs) ||
            !PatchSafety.HasOnlyKnownPatches(mRefresh, PatchAllow.LuaCs) ||
            !PatchSafety.HasOnlyKnownPatches(mGetSuitability))
        {
            return;
        }

        harmony.Patch(mRefresh, prefix: Own(nameof(Pre_RefreshTreatmentSuitabilities)));
        harmony.Patch(mLoadAll, prefix: Own(nameof(Pre_LoadAllTreatments)), finalizer: Own(nameof(Final_LoadAllTreatments)));
        count += 2;
    }

    private static IEnumerable<CodeInstruction> Transpile_CreateAndPlace(IEnumerable<CodeInstruction> instructions)
    {
        MethodInfo mSort = typeof(Enumerable).GetMethods()
            .Single(m => m.Name == nameof(Enumerable.OrderBy) && m.GetParameters().Length == 2)
            .MakeGenericMethod(typeof(ItemPrefab), typeof(uint));
        MethodInfo mSortOnce = AccessTools.Method(typeof(RoundLoadingOpt), nameof(SortOnce));

        foreach (CodeInstruction instruction in instructions)
        {
            if (instruction.Calls(mSort))
            {
                instruction.opcode = OpCodes.Call;
                instruction.operand = mSortOnce;
                itemSortReplaced = true;
            }
            yield return instruction;
        }
    }

    // [Karto] The game reads this sequence once per container, and sorts every item prefab again each time.
    private static IOrderedEnumerable<ItemPrefab> SortOnce(IEnumerable<ItemPrefab> prefabs, Func<ItemPrefab, uint> key)
    {
        SortedPrefabs sorted = new(prefabs.OrderBy(key));
        EndItemPlacing();
        foreach (ItemPrefab prefab in sorted)
        {
            foreach (PreferredContainer container in prefab.PreferredContainers)
            {
                preferredContainers.UnionWith(container.Primary);
            }
        }
        placingItems = true;
        return sorted;
    }

    private static void EndItemPlacing()
    {
        placingItems = false;
        lastContainer = null;
        preferredContainers.Clear();
    }

    private static bool Pre_CanSpawnIn(ItemPrefab container, ref bool __result)
    {
        if (!placingItems) { return true; }

        if (!ReferenceEquals(container, lastContainer))
        {
            lastContainer = container;
            lastContainerPreferred = preferredContainers.Contains(container.Identifier) || preferredContainers.Overlaps(container.Tags);
        }
        if (lastContainerPreferred) { return true; }

        SkippedContainerChecks++;
        __result = false;
        return false;
    }

    private static void Pre_GetAvailableModules(List<OutpostModuleFile>? moduleFiles)
    {
        if (moduleFiles == null) { return; }

        ConcurrentDictionary<string, XDocument> documents = new();
        IEnumerable<string> paths = moduleFiles.Select(f => f.Path.Value).Distinct().Where(p => System.IO.Path.GetExtension(p) == ".sub");
        Parallel.ForEach(paths, path => ReadModule(path, documents));
        ParallelModuleReads += documents.Count;
        moduleDocuments = documents;
    }

    private static void Final_GetAvailableModules()
    {
        moduleDocuments = null;
    }

    private static void ReadModule(string path, ConcurrentDictionary<string, XDocument> documents)
    {
        try
        {
            using Stream stream = SaveUtil.DecompressFileToStream(path);
            using XmlReader reader = XMLExtensions.CreateReader(stream);
            documents[path] = XDocument.Load(reader);
        }
        catch
        {
            // [Karto] The game then opens the file itself, with its own retries and error messages.
        }
    }

    private static bool Pre_OpenFile(string file, ref Exception? exception, ref XDocument? __result)
    {
        if (moduleDocuments == null || !moduleDocuments.TryRemove(file, out XDocument? document)) { return true; }

        exception = null;
        __result = document;
        return false;
    }

    private static void Pre_SanityCheckUpgrades(UpgradeManager __instance)
    {
        boughtUpgrades.Clear();
        foreach (UpgradeCategory category in UpgradeCategory.Categories)
        {
            foreach (UpgradePrefab prefab in UpgradePrefab.Prefabs)
            {
                if (__instance.GetRealUpgradeLevel(prefab, category) != 0)
                {
                    boughtUpgrades.Add((category, prefab));
                }
            }
        }
        checkingUpgrades = true;
    }

    private static void EndUpgradeChecks()
    {
        checkingUpgrades = false;
        boughtUpgrades.Clear();
    }

    private static bool Pre_TryFixUpgrade(UpgradeCategory category, UpgradePrefab prefab)
    {
        if (!checkingUpgrades || boughtUpgrades.Contains((category, prefab))) { return true; }

        SkippedUpgradeChecks++;
        return false;
    }

    private static void Pre_LoadAllTreatments()
    {
        treatingItems = ItemPrefab.Prefabs.Where(p => ItemTreatmentSuitability(p).Count > 0).ToList();
    }

    private static void Final_LoadAllTreatments()
    {
        treatingItems = null;
    }

    private static bool Pre_RefreshTreatmentSuitabilities(AfflictionPrefab __instance)
    {
        if (treatingItems == null) { return true; }

        Dictionary<Identifier, float> suitabilities = new();
        bool hasTreatments = false;
        foreach (ItemPrefab prefab in treatingItems)
        {
            float suitability = prefab.GetTreatmentSuitability(__instance.Identifier) + prefab.GetTreatmentSuitability(__instance.AfflictionType);
            if (!MathUtils.NearlyEqual(suitability, 0f) && suitabilities.TryAdd(prefab.Identifier, suitability))
            {
                hasTreatments |= suitability > 0f;
            }
        }

        RebuiltTreatmentLists++;
        SetHasTreatments(__instance, hasTreatments);
        SetTreatmentSuitabilities(__instance, suitabilities.ToImmutableDictionary());
        return false;
    }

    private sealed class SortedPrefabs : IOrderedEnumerable<ItemPrefab>
    {
        private readonly IOrderedEnumerable<ItemPrefab> source;
        private readonly List<ItemPrefab> prefabs;

        public SortedPrefabs(IOrderedEnumerable<ItemPrefab> source)
        {
            this.source = source;
            prefabs = source.ToList();
        }

        public IOrderedEnumerable<ItemPrefab> CreateOrderedEnumerable<TKey>(Func<ItemPrefab, TKey> keySelector, IComparer<TKey>? comparer, bool descending)
        {
            return source.CreateOrderedEnumerable(keySelector, comparer, descending);
        }

        public IEnumerator<ItemPrefab> GetEnumerator() => prefabs.GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
