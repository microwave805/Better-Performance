using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;

namespace BaroTurbo;

internal interface ITurboModule
{
    string Name { get; }
    int PatchedCount { get; }
    bool IncludeInProfilerSummary(bool isSkipped) => false;
    IEnumerable<MethodBase>? GetExtraFingerprintedMethods() => null;
    void Apply(Harmony harmony);
    void OnUnpatched();
    void ResetCounters();
    void OnRoundBoundary();
    string GetSummary();
}
