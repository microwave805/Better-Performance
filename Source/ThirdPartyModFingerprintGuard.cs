using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;

namespace BaroTurbo;

internal static class ThirdPartyModFingerprintGuard
{
    private const string BinaryDumpPrefix = "-- This script was decoded from a binary dump";

    private static readonly object skippedLock = new();
    private static readonly Dictionary<string, string> skippedGuards = new(StringComparer.Ordinal);
    private static readonly HashSet<string> loggedSkipKeys = new(StringComparer.Ordinal);
    private static readonly ConditionalWeakTable<MethodBase, StrongBox<ulong>> csharpMethodHashCache = new();
    private static readonly ConditionalWeakTable<Type, MoonSharpAccessors> moonSharpAccessorsCache = new();
    private static readonly ConditionalWeakTable<object, StrongBox<ulong>> luaSourceHashCache = new();

    private static volatile bool enabled = true;
    private static volatile bool forceIgnoreFingerprints;

    internal static bool Enabled
    {
        get => enabled;
        set => enabled = value;
    }

    internal static bool ForceIgnoreFingerprints
    {
        get => forceIgnoreFingerprints;
        set => forceIgnoreFingerprints = value;
    }

    private sealed class MoonSharpAccessors
    {
        public readonly PropertyInfo? OwnerScript;
        public readonly PropertyInfo? EntryPoint;
        public readonly FieldInfo? ByteCode;
        public readonly MethodInfo? GetSourceCode;
        public readonly FieldInfo? CodeList;
        public readonly FieldInfo? SourceCodeRef;
        public readonly PropertyInfo? SourceIdx;
        public readonly PropertyInfo? SourceName;
        public readonly PropertyInfo? SourceCode;
        public readonly bool IsValid;

        public MoonSharpAccessors(Type closureType)
        {
            const BindingFlags pubInst = BindingFlags.Instance | BindingFlags.Public;
            const BindingFlags anyInst = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

            OwnerScript = closureType.GetProperty("OwnerScript", pubInst);
            EntryPoint = closureType.GetProperty("EntryPointByteCodeLocation", pubInst);

            Type? scriptType = OwnerScript?.PropertyType;
            ByteCode = scriptType?.GetField("m_ByteCode", BindingFlags.Instance | BindingFlags.NonPublic);
            GetSourceCode = scriptType?.GetMethod("GetSourceCode", pubInst, null, new[] { typeof(int) }, null);

            Type? byteCodeType = ByteCode?.FieldType;
            CodeList = byteCodeType?.GetField("Code", anyInst);

            Type? instrType = TryGetCollectionElementType(CodeList?.FieldType);
            SourceCodeRef = instrType?.GetField("SourceCodeRef", anyInst);

            Type? sourceRefType = SourceCodeRef?.FieldType;
            SourceIdx = sourceRefType?.GetProperty("SourceIdx", anyInst);

            Type? sourceCodeType = GetSourceCode?.ReturnType;
            SourceName = sourceCodeType?.GetProperty("Name", pubInst);
            SourceCode = sourceCodeType?.GetProperty("Code", pubInst);

            IsValid = OwnerScript != null
                && EntryPoint != null
                && ByteCode != null
                && GetSourceCode != null
                && CodeList != null
                && SourceCodeRef != null
                && SourceIdx != null
                && SourceName != null
                && SourceCode != null;
        }

        private static Type? TryGetCollectionElementType(Type? type)
        {
            if (type == null) { return null; }
            if (type.IsArray) { return type.GetElementType(); }
            if (type.IsGenericType && type.GetGenericArguments().Length == 1)
            {
                return type.GetGenericArguments()[0];
            }

            Type[] interfaces = type.GetInterfaces();
            for (int i = 0; i < interfaces.Length; i++)
            {
                Type iface = interfaces[i];
                if (iface.IsGenericType && iface.GetGenericTypeDefinition() == typeof(IList<>))
                {
                    return iface.GetGenericArguments()[0];
                }
            }
            return null;
        }
    }

    internal static int GetSkippedCount()
    {
        lock (skippedLock)
        {
            return skippedGuards.Count;
        }
    }

    internal static void ResetSkipped()
    {
        lock (skippedLock)
        {
            skippedGuards.Clear();
            loggedSkipKeys.Clear();
        }
    }

    internal static void ClearCaches()
    {
        csharpMethodHashCache.Clear();
        moonSharpAccessorsCache.Clear();
        luaSourceHashCache.Clear();
    }

    internal static void ResetSkippedForRound()
    {
        RemoveSkippedByPrefix("HomeAndHarbor::", invert: true);
    }

    internal static void RemoveSkippedByPrefix(string prefix, bool invert = false)
    {
        lock (skippedLock)
        {
            if (skippedGuards.Count == 0) { return; }
            List<string>? toRemove = null;
            foreach (string key in skippedGuards.Keys)
            {
                bool matches = key.StartsWith(prefix, StringComparison.Ordinal);
                if (matches != invert)
                {
                    toRemove ??= new List<string>();
                    toRemove.Add(key);
                }
            }
            if (toRemove != null)
            {
                for (int i = 0; i < toRemove.Count; i++)
                {
                    skippedGuards.Remove(toRemove[i]);
                }
            }
        }
    }

    internal static void AppendSkippedSummary(StringBuilder sb)
    {
        lock (skippedLock)
        {
            foreach (KeyValuePair<string, string> kv in skippedGuards)
            {
                sb.Append($"\n  [ModGuard auto-skipped] {kv.Key}: {kv.Value}");
            }
        }
    }

    internal static bool VerifyCSharpMethod(string key, MethodBase? method)
    {
        if (!Enabled) { return false; }
        if (method == null)
        {
            RecordSkipped(key, "method missing or signature changed");
            return false;
        }
        if (ForceIgnoreFingerprints) { return true; }

        ulong actual;
        try
        {
            actual = ComputeCSharpMethodHash(method);
        }
        catch (Exception ex)
        {
            RecordSkipped(key, $"IL read failed: {ex.GetType().Name}");
            return false;
        }

        return VerifyExpectedHash(key, ThirdPartyModFingerprints.CSharpHashes, "missing baseline hash", "IL changed", actual);
    }

    internal static bool VerifyCSharpStructLayout(string key, Type? structType)
    {
        if (!Enabled) { return false; }
        if (structType == null)
        {
            RecordSkipped(key, "struct type missing");
            return false;
        }
        if (ForceIgnoreFingerprints) { return true; }

        ulong actual;
        try
        {
            actual = ComputeStructLayoutHash(structType);
        }
        catch (Exception ex)
        {
            RecordSkipped(key, $"struct layout read failed: {ex.GetType().Name}");
            return false;
        }

        return VerifyExpectedHash(key, ThirdPartyModFingerprints.CSharpHashes, "missing baseline struct hash", "struct layout changed", actual);
    }

    internal static bool VerifyLuaClosures(string key, params object?[] closures)
    {
        if (!Enabled || closures == null || closures.Length == 0) { return false; }
        for (int i = 0; i < closures.Length; i++)
        {
            if (closures[i] == null)
            {
                RecordSkipped(key, closures.Length == 1 ? "unable to read Lua source" : $"unable to read Lua source at index {i}");
                return false;
            }
        }
        if (ForceIgnoreFingerprints) { return true; }

        ulong actual;
        if (closures.Length == 1)
        {
            if (!TryComputeLuaClosureHash(closures[0]!, out actual))
            {
                RecordSkipped(key, "unable to read Lua source");
                return false;
            }
        }
        else
        {
            Span<ulong> parts = closures.Length <= 8 ? stackalloc ulong[closures.Length] : new ulong[closures.Length];
            for (int i = 0; i < closures.Length; i++)
            {
                if (!TryComputeLuaClosureHash(closures[i]!, out parts[i]))
                {
                    RecordSkipped(key, $"unable to read Lua source at index {i}");
                    return false;
                }
            }
            actual = CombineHashes(parts);
        }

        return VerifyExpectedHash(key, ThirdPartyModFingerprints.LuaHashes, "missing baseline Lua hash", "Lua code changed", actual);
    }

    internal static ulong ComputeCSharpMethodHash(MethodBase method)
    {
        if (csharpMethodHashCache.TryGetValue(method, out StrongBox<ulong>? cached))
        {
            return cached.Value;
        }

        ulong hash = VanillaMethodFingerprintGuard.ComputeNormalizedIlHash(method);
        MethodInfo? moveNext = method.GetCustomAttribute<IteratorStateMachineAttribute>()
            ?.StateMachineType
            ?.GetMethod("MoveNext", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        if (moveNext != null)
        {
            Span<ulong> parts = stackalloc ulong[2];
            parts[0] = hash;
            parts[1] = VanillaMethodFingerprintGuard.ComputeNormalizedIlHash(moveNext);
            hash = CombineHashes(parts);
        }

        csharpMethodHashCache.TryAdd(method, new StrongBox<ulong>(hash));
        return hash;
    }

    internal static ulong ComputeStructLayoutHash(Type structType)
    {
        FieldInfo[] fields = structType.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        Array.Sort(fields, static (a, b) => string.CompareOrdinal(a.Name, b.Name));

        ulong hash = VanillaMethodFingerprintGuard.FnvOffsetBasis;
        VanillaMethodFingerprintGuard.HashInt32(ref hash, fields.Length);
        for (int i = 0; i < fields.Length; i++)
        {
            VanillaMethodFingerprintGuard.HashString(ref hash, fields[i].Name);
            VanillaMethodFingerprintGuard.HashString(ref hash, VanillaMethodFingerprintGuard.FormatTypeName(fields[i].FieldType));
        }
        return hash;
    }

    internal static ulong ComputeLuaSourceTextHash(string code)
    {
        ulong hash = VanillaMethodFingerprintGuard.FnvOffsetBasis;
        int start = code.Length > 0 && code[0] == '\uFEFF' ? 1 : 0;
        for (int i = start; i < code.Length; i++)
        {
            char c = code[i];
            if (c == '\r')
            {
                if (i + 1 < code.Length && code[i + 1] == '\n')
                {
                    i++;
                }
                c = '\n';
            }
            VanillaMethodFingerprintGuard.HashByte(ref hash, (byte)c);
            VanillaMethodFingerprintGuard.HashByte(ref hash, (byte)(c >> 8));
        }
        return hash;
    }

    internal static ulong CombineHashes(ReadOnlySpan<ulong> hashes)
    {
        if (hashes.Length == 1) { return hashes[0]; }
        ulong hash = VanillaMethodFingerprintGuard.FnvOffsetBasis;
        VanillaMethodFingerprintGuard.HashInt32(ref hash, hashes.Length);
        for (int i = 0; i < hashes.Length; i++)
        {
            VanillaMethodFingerprintGuard.HashUInt64(ref hash, hashes[i]);
        }
        return hash;
    }

    internal static bool TryGetLuaSourceCode(
        object closure,
        out string? name,
        out string? code,
        out object? sourceCodeObj)
    {
        name = null;
        code = null;
        sourceCodeObj = null;
        if (closure == null) { return false; }

        try
        {
            MoonSharpAccessors acc = moonSharpAccessorsCache.GetValue(
                closure.GetType(),
                static t => new MoonSharpAccessors(t));
            if (!acc.IsValid) { return false; }

            object? script = acc.OwnerScript!.GetValue(closure);
            object? epObj = acc.EntryPoint!.GetValue(closure);
            if (script == null || epObj is not int entryPoint || entryPoint < 0) { return false; }

            object? byteCode = acc.ByteCode!.GetValue(script);
            if (byteCode == null) { return false; }

            if (acc.CodeList!.GetValue(byteCode) is not IList codeList || entryPoint >= codeList.Count)
            {
                return false;
            }

            int scanLimit = Math.Min(codeList.Count, entryPoint + 16);
            for (int i = entryPoint; i < scanLimit; i++)
            {
                object? instr = codeList[i];
                if (instr == null) { continue; }
                object? sourceRef = acc.SourceCodeRef!.GetValue(instr);
                if (sourceRef == null) { continue; }

                if (acc.SourceIdx!.GetValue(sourceRef) is int srcIdx && srcIdx >= 0)
                {
                    object? sc = acc.GetSourceCode!.Invoke(script, new object[] { srcIdx });
                    if (sc != null)
                    {
                        sourceCodeObj = sc;
                        name = acc.SourceName!.GetValue(sc) as string;
                        code = acc.SourceCode!.GetValue(sc) as string;
                        return true;
                    }
                }
                break;
            }

            return false;
        }
        catch
        {
            name = null;
            code = null;
            sourceCodeObj = null;
            return false;
        }
    }

    internal static bool TryComputeLuaClosureHash(object closure, out ulong hash)
    {
        hash = 0;
        if (!TryGetLuaSourceCode(closure, out _, out string? code, out object? sourceCodeObj) ||
            sourceCodeObj == null ||
            string.IsNullOrEmpty(code) ||
            code.StartsWith(BinaryDumpPrefix, StringComparison.Ordinal))
        {
            return false;
        }

        if (luaSourceHashCache.TryGetValue(sourceCodeObj, out StrongBox<ulong>? cached))
        {
            hash = cached.Value;
            return true;
        }

        hash = ComputeLuaSourceTextHash(code);
        luaSourceHashCache.TryAdd(sourceCodeObj, new StrongBox<ulong>(hash));
        return true;
    }

    private static bool VerifyExpectedHash(
        string key,
        Dictionary<string, ulong[]> table,
        string missingMsg,
        string changedLabel,
        ulong actual)
    {
        if (!table.TryGetValue(key, out ulong[]? expected) || expected.Length == 0)
        {
            RecordSkipped(key, missingMsg);
            return false;
        }

        if (ContainsHash(expected, actual))
        {
            return true;
        }

        RecordSkipped(key, $"{changedLabel} (got 0x{actual:X16})");
        return false;
    }

    private static bool ContainsHash(ulong[] expected, ulong actual)
    {
        for (int i = 0; i < expected.Length; i++)
        {
            if (expected[i] == actual) { return true; }
        }
        return false;
    }

    private static void RecordSkipped(string key, string reason)
    {
        bool shouldLog;
        lock (skippedLock)
        {
            shouldLog = loggedSkipKeys.Add(key);
            skippedGuards[key] = reason;
        }

        if (shouldLog)
        {
            BaroTurboPlugin.LogWarning($"Mod update changed {key} ({reason}); auto-skipped its optimization.");
        }
    }
}
