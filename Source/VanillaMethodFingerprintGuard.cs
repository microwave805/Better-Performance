using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Text;
using Barotrauma;
using HarmonyLib;

namespace BaroTurbo;

internal static class VanillaMethodFingerprintGuard
{
    internal static readonly Version TargetGameVersion = new(1, 15, 40, 0);
    internal const ulong FnvOffsetBasis = 14695981039346656037UL;
    private const ulong FnvPrime = 1099511628211UL;
    private const int MaxRecursiveLambdaHashDepth = 4;

    private static readonly HashSet<string> GuardedAssemblyNames = new(StringComparer.Ordinal)
    {
        "Barotrauma",
        "DedicatedServer",
        "BarotraumaCore",
        "MonoGame.Framework.Windows.NetStandard",
        "MonoGame.Framework.Linux.NetStandard",
        "Farseer.NetStandard",
    };

    internal static readonly IReadOnlyDictionary<string, ulong> ExpectedHashes = CollectExpectedHashes();

    // [Karto] The Linux game is compiled on its own, so the same method often ends up with another fingerprint there.
    private static Dictionary<string, ulong> CollectExpectedHashes()
    {
        var hashes = new Dictionary<string, ulong>(VanillaMethodFingerprints.ExpectedHashes, StringComparer.Ordinal);
#if !LINUX
        if (!OperatingSystem.IsLinux()) { return hashes; }
#endif
        foreach ((string method, ulong hash) in LinuxMethodFingerprints.Hashes)
        {
            hashes[method] = hash;
        }
        return hashes;
    }

    internal static Version GetRunningGameVersion()
    {
        return typeof(GameMain).Assembly.GetName().Version ?? TargetGameVersion;
    }

    internal static bool IsExactTargetGameVersion()
    {
        return GetRunningGameVersion() == TargetGameVersion;
    }

    internal static bool IsGuardedAssembly(Assembly? assembly)
    {
        string? name = assembly?.GetName().Name;
        return name != null && GuardedAssemblyNames.Contains(name);
    }

    internal static string GetMethodKey(MethodBase method) => GetMethodKeyInternal(method, normalizeCompilerGenerated: false);

    internal static ulong ComputeNormalizedIlHash(MethodBase method)
    {
        return ComputeNormalizedIlHashInternal(method, method.DeclaringType?.Assembly, 0, null);
    }

    private static ulong ComputeNormalizedIlHashInternal(
        MethodBase method,
        Assembly? rootAssembly,
        int depth,
        Dictionary<MethodBase, int>? visited)
    {
        List<CodeInstruction> instructions = PatchProcessor.GetOriginalInstructions(method);
        var labelToIndex = new Dictionary<Label, int>(instructions.Count / 4 + 4);
        for (int i = 0; i < instructions.Count; i++)
        {
            List<Label> labels = instructions[i].labels;
            for (int j = 0; j < labels.Count; j++)
            {
                labelToIndex[labels[j]] = i;
            }
        }

        ulong hash = FnvOffsetBasis;
        HashInt32(ref hash, instructions.Count);

        for (int i = 0; i < instructions.Count; i++)
        {
            CodeInstruction inst = instructions[i];
            HashInt32(ref hash, inst.opcode.Value);
            HashOperand(ref hash, inst.operand, labelToIndex, rootAssembly, depth, ref visited);
        }
        return hash;
    }

    private static bool VerifyTargetMethodHash(
        MethodBase target,
        IReadOnlyDictionary<string, ulong> expectedHashes,
        out string? mismatchDetail)
    {
        mismatchDetail = null;
        string key = GetMethodKey(target);
        if (!expectedHashes.TryGetValue(key, out ulong expected))
        {
            mismatchDetail = $"{key} (missing baseline hash)";
            return false;
        }

        ulong actual;
        try
        {
            actual = ComputeNormalizedIlHash(target);
        }
        catch (Exception ex)
        {
            mismatchDetail = $"{key} (IL read failed: {ex.GetType().Name})";
            return false;
        }

        if (actual != expected)
        {
            mismatchDetail = $"{key} (expected 0x{expected:X16}, got 0x{actual:X16})";
            return false;
        }

        return true;
    }

    internal static bool VerifyOwnerPrefixFingerprints(
        Harmony harmony,
        Type ownerType,
        IReadOnlyDictionary<string, ulong> expectedHashes,
        out string? mismatchDetail,
        IEnumerable<MethodBase>? extraTargets = null)
    {
        mismatchDetail = null;

        foreach (MethodBase target in harmony.GetPatchedMethods())
        {
            if (target == null || !IsGuardedAssembly(target.DeclaringType?.Assembly))
            {
                continue;
            }

            Patches? info = Harmony.GetPatchInfo(target);
            if (info == null) { continue; }

            bool hasBoolPrefixFromOwner = false;
            for (int i = 0; i < info.Prefixes.Count; i++)
            {
                MethodInfo? pm = info.Prefixes[i].PatchMethod;
                if (pm != null && pm.ReturnType == typeof(bool) && IsOwnedByType(pm.DeclaringType, ownerType))
                {
                    hasBoolPrefixFromOwner = true;
                    break;
                }
            }
            if (!hasBoolPrefixFromOwner) { continue; }

            if (!VerifyTargetMethodHash(target, expectedHashes, out mismatchDetail))
            {
                return false;
            }
        }

        if (extraTargets != null)
        {
            foreach (MethodBase target in extraTargets)
            {
                if (target == null || !IsGuardedAssembly(target.DeclaringType?.Assembly))
                {
                    continue;
                }

                if (!VerifyTargetMethodHash(target, expectedHashes, out mismatchDetail))
                {
                    return false;
                }
            }
        }

        return true;
    }

    internal static int UnpatchOwnerFromHarmony(Harmony harmony, Type ownerType)
    {
        var toRemove = new List<(MethodBase Target, MethodInfo Patch)>();
        foreach (MethodBase target in harmony.GetPatchedMethods())
        {
            if (target == null) { continue; }
            Patches? info = Harmony.GetPatchInfo(target);
            if (info == null) { continue; }

            CollectOwned(toRemove, target, info.Prefixes, ownerType);
            CollectOwned(toRemove, target, info.Postfixes, ownerType);
            CollectOwned(toRemove, target, info.Transpilers, ownerType);
            CollectOwned(toRemove, target, info.Finalizers, ownerType);
            CollectOwned(toRemove, target, info.ILManipulators, ownerType);
        }

        for (int i = 0; i < toRemove.Count; i++)
        {
            harmony.Unpatch(toRemove[i].Target, toRemove[i].Patch);
        }
        return toRemove.Count;
    }

    internal static Dictionary<string, ulong> CollectAllPrefixFingerprints(Harmony harmony)
    {
        var result = new Dictionary<string, ulong>(StringComparer.Ordinal);
        foreach (MethodBase target in harmony.GetPatchedMethods())
        {
            if (target == null || !IsGuardedAssembly(target.DeclaringType?.Assembly))
            {
                continue;
            }

            Patches? info = Harmony.GetPatchInfo(target);
            if (info == null) { continue; }

            bool hasBoolPrefix = false;
            for (int i = 0; i < info.Prefixes.Count; i++)
            {
                MethodInfo? pm = info.Prefixes[i].PatchMethod;
                if (pm != null && pm.ReturnType == typeof(bool) &&
                    info.Prefixes[i].owner.StartsWith("BaroTurbo.", StringComparison.Ordinal))
                {
                    hasBoolPrefix = true;
                    break;
                }
            }
            if (!hasBoolPrefix) { continue; }

            string key = GetMethodKey(target);
            if (!result.ContainsKey(key))
            {
                result[key] = ComputeNormalizedIlHash(target);
            }
        }

        foreach (MethodBase target in BaroTurboPlugin.CollectExtraFingerprintedMethods())
        {
            if (target == null || !IsGuardedAssembly(target.DeclaringType?.Assembly))
            {
                continue;
            }

            string key = GetMethodKey(target);
            if (!result.ContainsKey(key))
            {
                result[key] = ComputeNormalizedIlHash(target);
            }
        }

        return result;
    }

    private static void CollectOwned(
        List<(MethodBase Target, MethodInfo Patch)> dest,
        MethodBase target,
        System.Collections.ObjectModel.ReadOnlyCollection<Patch> list,
        Type ownerType)
    {
        for (int i = 0; i < list.Count; i++)
        {
            MethodInfo? pm = list[i].PatchMethod;
            if (pm != null && IsOwnedByType(pm.DeclaringType, ownerType))
            {
                dest.Add((target, pm));
            }
        }
    }

    private static bool IsOwnedByType(Type? candidate, Type ownerType)
    {
        while (candidate != null)
        {
            if (candidate == ownerType) { return true; }
            candidate = candidate.DeclaringType;
        }
        return false;
    }

    internal static bool IsCompilerGeneratedName(string? name)
    {
        return !string.IsNullOrEmpty(name) && (name.IndexOf('<') >= 0 || name.IndexOf('>') >= 0);
    }

    internal static bool IsCompilerGeneratedType(Type? type)
    {
        while (type != null)
        {
            if (IsCompilerGeneratedName(type.Name))
            {
                return true;
            }
            type = type.DeclaringType;
        }
        return false;
    }

    internal static string NormalizeCompilerGeneratedName(string name)
    {
        if (!IsCompilerGeneratedName(name))
        {
            return name;
        }

        var sb = new StringBuilder(name.Length);
        int i = 0;
        int len = name.Length;
        while (i < len)
        {
            if (name[i] == '<' && i + 1 < len && char.IsAsciiDigit(name[i + 1]))
            {
                int p = i + 1;
                while (p < len && char.IsAsciiDigit(name[p]))
                {
                    p++;
                }
                if (p + 2 < len && name[p] == '>' && name[p + 1] == '_' && name[p + 2] == '_')
                {
                    sb.Append("<>__");
                    i = p + 3;
                    continue;
                }
            }

            if (name[i] == '>' && i + 3 < len && name[i + 2] == '_' && name[i + 3] == '_')
            {
                sb.Append(name, i, 4);
                i += 4;

                const string displayClass = "DisplayClass";
                if (name[i - 3] == 'c' &&
                    i + displayClass.Length <= len &&
                    string.CompareOrdinal(name, i, displayClass, 0, displayClass.Length) == 0)
                {
                    sb.Append(displayClass);
                    i += displayClass.Length;
                }

                int afterDigits = SkipOrdinalSuffix(name, i);
                if (afterDigits > i)
                {
                    i = afterDigits;
                }
                continue;
            }

            if (name[i] == '|')
            {
                int afterDigits = SkipOrdinalSuffix(name, i + 1);
                if (afterDigits > i + 1)
                {
                    i = afterDigits;
                    continue;
                }
            }

            sb.Append(name[i]);
            i++;
        }

        return sb.ToString();
    }

    private static int SkipOrdinalSuffix(string s, int start)
    {
        int len = s.Length;
        int p = start;
        if (p >= len || !char.IsAsciiDigit(s[p]))
        {
            return start;
        }
        while (p < len && char.IsAsciiDigit(s[p]))
        {
            p++;
        }
        if (p < len && s[p] == '_')
        {
            int afterUnderscore = p + 1;
            if (afterUnderscore < len && char.IsAsciiDigit(s[afterUnderscore]))
            {
                p = afterUnderscore;
                while (p < len && char.IsAsciiDigit(s[p]))
                {
                    p++;
                }
            }
        }
        if (p < len && s[p] != '>' && s[p] != '`' && s[p] != '+')
        {
            return start;
        }
        return p;
    }

    internal static string FormatTypeName(Type? type) => FormatTypeNameInternal(type, normalizeCompilerGenerated: false);

    private static string FormatTypeNameInternal(Type? type, bool normalizeCompilerGenerated)
    {
        if (type == null) { return "<null>"; }
        if (type.IsByRef) { return FormatTypeNameInternal(type.GetElementType(), normalizeCompilerGenerated) + "&"; }
        if (type.IsArray) { return FormatTypeNameInternal(type.GetElementType(), normalizeCompilerGenerated) + "[]"; }
        if (type.IsGenericParameter) { return "!" + type.Name; }
        if (type.IsGenericType)
        {
            Type def = type.GetGenericTypeDefinition();
            string rawBaseName = def.FullName ?? def.Name;
            string baseName = normalizeCompilerGenerated ? NormalizeCompilerGeneratedName(rawBaseName) : rawBaseName;
            Type[] args = type.GetGenericArguments();
            string[] argNames = new string[args.Length];
            for (int i = 0; i < args.Length; i++)
            {
                argNames[i] = FormatTypeNameInternal(args[i], normalizeCompilerGenerated);
            }
            return $"{baseName}[{string.Join(",", argNames)}]";
        }
        string rawName = type.FullName ?? type.Name;
        return normalizeCompilerGenerated ? NormalizeCompilerGeneratedName(rawName) : rawName;
    }

    private static string GetMethodKeyInternal(MethodBase method, bool normalizeCompilerGenerated)
    {
        string typeName = FormatTypeNameInternal(method.DeclaringType, normalizeCompilerGenerated);
        string methodName = normalizeCompilerGenerated ? NormalizeCompilerGeneratedName(method.Name) : method.Name;
        ParameterInfo[] parameters = method.GetParameters();
        if (parameters.Length == 0)
        {
            return $"{typeName}.{methodName}()";
        }

        string[] paramNames = new string[parameters.Length];
        for (int i = 0; i < parameters.Length; i++)
        {
            paramNames[i] = FormatTypeNameInternal(parameters[i].ParameterType, normalizeCompilerGenerated);
        }
        return $"{typeName}.{methodName}({string.Join(",", paramNames)})";
    }

    private static void HashOperand(
        ref ulong hash,
        object? operand,
        Dictionary<Label, int> labelToIndex,
        Assembly? rootAssembly,
        int depth,
        ref Dictionary<MethodBase, int>? visited)
    {
        switch (operand)
        {
            case null:
                HashByte(ref hash, 0);
                return;
            case MethodBase mb:
                if (IsCompilerGeneratedName(mb.Name) || IsCompilerGeneratedType(mb.DeclaringType))
                {
                    HashByte(ref hash, 12);
                    HashString(ref hash, GetMethodKeyInternal(mb, normalizeCompilerGenerated: true));
                    Assembly? mbAssembly = mb.DeclaringType?.Assembly;
                    if (((rootAssembly != null && ReferenceEquals(mbAssembly, rootAssembly)) || IsGuardedAssembly(mbAssembly)) &&
                        depth < MaxRecursiveLambdaHashDepth &&
                        mb.GetMethodBody() != null)
                    {
                        visited ??= new Dictionary<MethodBase, int>();
                        if (!visited.TryGetValue(mb, out int firstSeenId))
                        {
                            visited[mb] = visited.Count;
                            HashByte(ref hash, 1);
                            HashUInt64(ref hash, ComputeNormalizedIlHashInternal(mb, rootAssembly, depth + 1, visited));
                        }
                        else
                        {
                            HashByte(ref hash, 0);
                            HashInt32(ref hash, firstSeenId);
                        }
                    }
                    return;
                }
                HashByte(ref hash, 1);
                HashString(ref hash, GetMethodKey(mb));
                return;
            case FieldInfo fi:
                HashByte(ref hash, 2);
                HashString(ref hash, FormatTypeNameInternal(fi.DeclaringType, normalizeCompilerGenerated: true));
                HashString(ref hash, NormalizeCompilerGeneratedName(fi.Name));
                HashString(ref hash, FormatTypeNameInternal(fi.FieldType, normalizeCompilerGenerated: true));
                return;
            case Type ty:
                HashByte(ref hash, 3);
                HashString(ref hash, FormatTypeNameInternal(ty, normalizeCompilerGenerated: true));
                return;
            case string s:
                HashByte(ref hash, 4);
                HashString(ref hash, s);
                return;
            case Label lbl:
                HashByte(ref hash, 5);
                HashInt32(ref hash, labelToIndex.TryGetValue(lbl, out int idx) ? idx : -1);
                return;
            case Label[] lbls:
                HashByte(ref hash, 6);
                HashInt32(ref hash, lbls.Length);
                for (int i = 0; i < lbls.Length; i++)
                {
                    HashInt32(ref hash, labelToIndex.TryGetValue(lbls[i], out int targetIdx) ? targetIdx : -1);
                }
                return;
            case LocalBuilder lb:
                HashByte(ref hash, 7);
                HashInt32(ref hash, lb.LocalIndex);
                HashString(ref hash, FormatTypeNameInternal(lb.LocalType, normalizeCompilerGenerated: true));
                return;
            case sbyte v:
                HashByte(ref hash, 8);
                HashInt64(ref hash, v);
                return;
            case byte v:
                HashByte(ref hash, 8);
                HashInt64(ref hash, v);
                return;
            case short v:
                HashByte(ref hash, 8);
                HashInt64(ref hash, v);
                return;
            case ushort v:
                HashByte(ref hash, 8);
                HashInt64(ref hash, v);
                return;
            case int v:
                HashByte(ref hash, 8);
                HashInt64(ref hash, v);
                return;
            case uint v:
                HashByte(ref hash, 8);
                HashInt64(ref hash, v);
                return;
            case long v:
                HashByte(ref hash, 8);
                HashInt64(ref hash, v);
                return;
            case ulong v:
                HashByte(ref hash, 8);
                HashInt64(ref hash, unchecked((long)v));
                return;
            case float v:
                HashByte(ref hash, 9);
                HashInt32(ref hash, BitConverter.SingleToInt32Bits(v));
                return;
            case double v:
                HashByte(ref hash, 10);
                HashInt64(ref hash, BitConverter.DoubleToInt64Bits(v));
                return;
            default:
                HashByte(ref hash, 11);
                HashString(ref hash, operand.ToString() ?? string.Empty);
                return;
        }
    }

    internal static void HashByte(ref ulong hash, byte b)
    {
        hash ^= b;
        hash *= FnvPrime;
    }

    internal static void HashInt32(ref ulong hash, int value)
    {
        HashByte(ref hash, (byte)value);
        HashByte(ref hash, (byte)(value >> 8));
        HashByte(ref hash, (byte)(value >> 16));
        HashByte(ref hash, (byte)(value >> 24));
    }

    private static void HashInt64(ref ulong hash, long value)
    {
        HashUInt64(ref hash, unchecked((ulong)value));
    }

    internal static void HashUInt64(ref ulong hash, ulong value)
    {
        HashInt32(ref hash, unchecked((int)value));
        HashInt32(ref hash, unchecked((int)(value >> 32)));
    }

    internal static void HashString(ref ulong hash, string s)
    {
        HashInt32(ref hash, s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            HashByte(ref hash, (byte)c);
            HashByte(ref hash, (byte)(c >> 8));
        }
    }
}
