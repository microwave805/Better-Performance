#if CLIENT
using System.Collections;
using System.Reflection;
using HarmonyLib;

namespace BaroTurbo;

// [Karto] LuaCs starts a new engine for every loaded save. Its events never forget the functions of the old one, and a single one keeps the whole last round in memory.
internal sealed partial class ClientMemoryOpt
{
    private const string LuaRegistry = "MoonSharp.Interpreter.Interop.UserDataRegistries.TypeDescriptorRegistry";
    private static readonly string[] luaRegistryFields = { "s_TypeRegistry", "s_TypeRegistryHistory" };

    private static readonly List<WeakReference> retiredEngines = new();
    private static WeakReference? runningEngine;
    private static object? luaSetup;

    private static object? LuaEngine => LuaSetupMember("Lua");

    private static void ForgetEngines()
    {
        retiredEngines.Clear();
        runningEngine = null;
        luaSetup = null;
    }

    private static object? LuaSetupMember(string name)
    {
        // [Karto] The game can hold a second copy of LuaCs that never starts.
        luaSetup ??= AppDomain.CurrentDomain.GetAssemblies()
            .Select(a => a.GetType("Barotrauma.LuaCsSetup"))
            .OfType<Type>()
            .Select(t => t.GetField("_luaCsSetup", AF)?.GetValue(null))
            .FirstOrDefault(s => s != null);
        return luaSetup?.GetType().GetProperty(name, AF)?.GetValue(luaSetup);
    }

    private static void ReleaseOldEngines()
    {
        object? engine = LuaEngine;
        if (engine == runningEngine?.Target) { return; }

        if (runningEngine is { IsAlive: true }) { retiredEngines.Add(runningEngine); }
        runningEngine = engine == null ? null : new WeakReference(engine);
        retiredEngines.RemoveAll(e => !e.IsAlive);

        foreach (WeakReference retired in retiredEngines)
        {
            if (retired.Target is { } old && Release(old)) { OldLuaEngines++; }
        }
    }

    private static bool Release(object engine)
    {
        bool any = ForgetDelayedCalls(engine);
        Type registry = engine.GetType().Assembly.GetType(LuaRegistry, throwOnError: true)!;

        foreach (string field in luaRegistryFields)
        {
            foreach (object type in ((IDictionary)AccessTools.Field(registry, field).GetValue(null)!).Values.Cast<object>().ToList())
            {
                if (AccessTools.Field(type.GetType(), "m_Members")?.GetValue(type) is not IDictionary members) { continue; }

                foreach (object member in members.Values.Cast<object>().Where(m => m.GetType().Name == "EventMemberDescriptor").ToList())
                {
                    any |= Detach(member, engine);
                }
            }
        }

        return any;
    }

    private static bool ForgetDelayedCalls(object engine)
    {
        if (LuaSetupMember("Timer") is not { } timer || AccessTools.Field(timer.GetType(), "timedActions").GetValue(timer) is not IList waiting) { return false; }
        bool any = false;

        lock (waiting)
        {
            for (int i = waiting.Count - 1; i >= 0; i--)
            {
                Delegate action = (Delegate)AccessTools.Property(waiting[i]!.GetType(), "Action").GetValue(waiting[i])!;
                object? function = action.Target?.GetType().GetField("v", AF)?.GetValue(action.Target);
                object? closure = function?.GetType().GetProperty("Function", AF)?.GetValue(function);
                if (closure == null || closure.GetType().GetProperty("OwnerScript", AF)?.GetValue(closure) != engine) { continue; }

                waiting.RemoveAt(i);
                any = true;
            }
        }

        return any;
    }

    private static bool Detach(object member, object engine)
    {
        Type type = member.GetType();
        object callbacks = AccessTools.Field(type, "m_Callbacks").GetValue(member)!;
        IDictionary bySender = (IDictionary)AccessTools.Field(callbacks.GetType(), "m_Map").GetValue(callbacks)!;
        MethodInfo removeValue = AccessTools.Method(callbacks.GetType(), "RemoveValue");
        bool any = false;

        foreach (object sender in bySender.Keys.Cast<object>().ToList())
        {
            foreach (object function in ((IEnumerable)bySender[sender]!).Cast<object>().ToList())
            {
                if (AccessTools.Property(function.GetType(), "OwnerScript").GetValue(function) != engine) { continue; }

                any = true;
                if ((bool)removeValue.Invoke(callbacks, new[] { sender, function })!)
                {
                    AccessTools.Method(type, "UnregisterCallback").Invoke(member, new[] { sender });
                }
            }
        }

        return any;
    }
}
#endif
