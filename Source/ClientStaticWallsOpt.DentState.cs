#if CLIENT
using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using Barotrauma;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace BaroTurbo;

internal sealed partial class ClientStaticWallsOpt
{
    private readonly record struct Dent(int Shape, bool IsTorn);

    // [Karto] The Hull Deformation mod is compiled while the game runs, so it can only be asked by name.
    private static class DentState
    {
        private const string Space = "DirectionalHullDeformation.";

        private static Func<Structure, object?>? find;
        private static Func<object, int, Vector2>? offset;
        private static Func<Structure, bool>? isTorn;
        private static Action? refill;

        // [Karto] The mod has its own flag for walls at rest, but it often stays off long after the wall stopped bending.
        public static Dent Of(Structure structure)
        {
            if (find == null)
            {
                return default;
            }

            bool torn = isTorn!(structure);

            if (find(structure) is not { } dent)
            {
                return new Dent(0, torn);
            }

            var shape = new HashCode();

            for (int i = 0; i < structure.SectionCount; i++)
            {
                shape.Add(offset!(dent, i));
            }

            return new Dent(shape.ToHashCode(), torn);
        }

        // [Karto] The mod draws dents coarser after too many draws in a tick. A kept wall is drawn once and not every frame, so each may have all of it.
        public static void RefillDetail()
        {
            refill?.Invoke();
        }

        public static void Connect()
        {
            find = null;
            Type? manager = AccessTools.TypeByName(Space + "HullDeformationManager");

            if (manager == null)
            {
                return;
            }

            Type panels = AccessTools.TypeByName(Space + "VisualWallDetachmentManager");
            Type allowance = AccessTools.TypeByName(Space + "HullVisualPerformanceBudget");
            ParameterExpression wall = Expression.Parameter(typeof(Structure));
            ParameterExpression dent = Expression.Parameter(typeof(object));
            ParameterExpression section = Expression.Parameter(typeof(int));
            MethodCallExpression get = Expression.Call(AccessTools.Method(manager, "Get"), wall);
            isTorn = Expression.Lambda<Func<Structure, bool>>(Expression.Call(AccessTools.Method(panels, "HasDetachedSections"), wall), wall).Compile();
            offset = Expression.Lambda<Func<object, int, Vector2>>(Expression.Call(Expression.Convert(dent, get.Type), AccessTools.Method(get.Type, "GetCurrentOffset"), section), dent, section).Compile();
            refill = Expression.Lambda<Action>(Expression.Call(AccessTools.Method(allowance, "BeginFrame"), Expression.Property(null, AccessTools.Property(panels, "ActivePanelCount")))).Compile();
            find = Expression.Lambda<Func<Structure, object?>>(get, wall).Compile();
        }
    }
}
#endif
