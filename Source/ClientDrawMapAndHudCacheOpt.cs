#if CLIENT
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Barotrauma;
using Barotrauma.Extensions;
using Barotrauma.Items.Components;
using Barotrauma.Lights;
using Barotrauma.Particles;
using FarseerPhysics;
using FarseerPhysics.Collision;
using FarseerPhysics.Dynamics;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;

namespace BaroTurbo;

internal sealed partial class ClientDrawMapAndHudCacheOpt : ITurboModule
{
    private const BindingFlags AF = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

    internal const float CharacterCullSafetyMargin = 400f;
    internal const float HighlightCullMargin = 300f;
    internal const float GrainSkipThreshold = 0.0001f;
    private const float NearbySubBorderMargin = 6500f;

    [UnsafeAccessor(UnsafeAccessorKind.StaticField, Name = "visibleEntities")]
    private static extern ref List<MapEntity>? SubVisibleEntities(Submarine? _);

    [UnsafeAccessor(UnsafeAccessorKind.StaticField, Name = "prevCullTime")]
    private static extern ref double SubPrevCullTime(Submarine? _);

    [UnsafeAccessor(UnsafeAccessorKind.StaticField, Name = "highlightedEntities")]
    private static extern ref HashSet<MapEntity> MapEntityHighlightedEntities(MapEntity? _);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "activeLights")]
    private static extern ref List<LightSource> LmActiveLights(LightManager lm);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "highlightedEntities")]
    private static extern ref List<Entity> LmHighlightedEntities(LightManager lm);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "highlightRaster")]
    private static extern ref Texture2D LmHighlightRaster(LightManager lm);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "currLightMapScale")]
    private static extern ref float LmCurrLightMapScale(LightManager lm);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "lights")]
    private static extern ref List<LightSource> LmLights(LightManager lm);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "activeShadowCastingLights")]
    private static extern ref List<LightSource> LmActiveShadowCastingLights(LightManager lm);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "recalculationCount")]
    private static extern ref int LmRecalculationCount(LightManager lm);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "lightEffect")]
    private static extern ref BasicEffect LmLightEffect(LightManager lm);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "gapGlowTexture")]
    private static extern ref Texture2D LmGapGlowTexture(LightManager lm);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "CreateRenderTargets")]
    private static extern void LmCreateRenderTargets(LightManager lm, GraphicsDevice graphics);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "UpdateHighlights")]
    private static extern bool LmUpdateHighlights(LightManager lm, GraphicsDevice graphics, SpriteBatch spriteBatch, Matrix spriteBatchTransform, Camera cam);

    [UnsafeAccessor(UnsafeAccessorKind.StaticMethod, Name = "set_ActiveLightCount")]
    private static extern void LmSetActiveLightCount(LightManager? _, int value);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "renderTarget")]
    private static extern ref RenderTarget2D GsRenderTarget(GameScreen gs);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "renderTargetWater")]
    private static extern ref RenderTarget2D GsRenderTargetWater(GameScreen gs);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "particles")]
    private static extern ref Particle[] PmParticles(ParticleManager pm);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "particleCount")]
    private static extern ref int PmParticleCount(ParticleManager pm);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "drawPosition")]
    private static extern ref Vector2 ParticleDrawPosition(Particle p);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "startDelay")]
    private static extern ref float ParticleStartDelay(Particle p);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "spriteIndex")]
    private static extern ref int ParticleSpriteIndex(Particle p);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "update")]
    private static extern ref bool HullUpdate(Hull h);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "objectGrid")]
    private static extern ref List<LevelObject>[,] LomObjectGrid(LevelObjectManager lom);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "currentGridIndices")]
    private static extern ref Rectangle LomCurrentGridIndices(LevelObjectManager lom);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "NextRefreshTime")]
    private static extern ref double LomNextRefreshTime(LevelObjectManager lom);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "RefreshVisibleObjects")]
    private static extern void LomRefreshVisibleObjects(LevelObjectManager lom, Rectangle currentIndices, BackgroundCreatureManager backgroundCreatureManager, float zoom);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "visibleObjectsMid")]
    private static extern ref List<ILevelRenderableObject> LomVisibleObjectsMid(LevelObjectManager lom);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "visibleObjectsFront")]
    private static extern ref List<ILevelRenderableObject> LomVisibleObjectsFront(LevelObjectManager lom);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "initialized")]
    private static extern ref bool DsInitialized(DeformableSprite ds);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "triangleCount")]
    private static extern ref int DsTriangleCount(DeformableSprite ds);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "vertexBuffer")]
    private static extern ref VertexBuffer DsVertexBuffer(DeformableSprite ds);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "flippedVertexBuffer")]
    private static extern ref VertexBuffer DsFlippedVertexBuffer(DeformableSprite ds);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "indexBuffer")]
    private static extern ref IndexBuffer DsIndexBuffer(DeformableSprite ds);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "uvTopLeft")]
    private static extern ref Vector2 DsUvTopLeft(DeformableSprite ds);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "uvBottomRight")]
    private static extern ref Vector2 DsUvBottomRight(DeformableSprite ds);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "uvTopLeftFlipped")]
    private static extern ref Vector2 DsUvTopLeftFlipped(DeformableSprite ds);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "uvBottomRightFlipped")]
    private static extern ref Vector2 DsUvBottomRightFlipped(DeformableSprite ds);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "deformAmount")]
    private static extern ref Vector2[]? DsDeformAmount(DeformableSprite ds);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "deformArrayWidth")]
    private static extern ref int DsDeformArrayWidth(DeformableSprite ds);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "deformArrayHeight")]
    private static extern ref int DsDeformArrayHeight(DeformableSprite ds);

    [UnsafeAccessor(UnsafeAccessorKind.StaticField, Name = "effect")]
    private static extern ref Effect? DsEffect(DeformableSprite? _);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "spritePos")]
    private static extern ref Point DsSpritePos(DeformableSprite ds);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "spriteSize")]
    private static extern ref Point DsSpriteSize(DeformableSprite ds);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "Init")]
    private static extern void DsInit(DeformableSprite ds);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "SetupVertexBuffers")]
    private static extern void DsSetupVertexBuffers(DeformableSprite ds);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "rotation")]
    private static extern ref float SpriteRotationField(Sprite s);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_texture")]
    private static extern Texture2D? SpriteTextureDirect(Sprite s);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "translateVertices")]
    private static extern ref Vector2 LightTranslateVertices(LightSource ls);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "texture")]
    private static extern ref Texture2D? LightTextureField(LightSource ls);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "CheckConvexHullsInRange")]
    private static extern void LightCheckConvexHullsInRange(LightSource ls);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "wallVertices")]
    private static extern ref VertexPositionColorTexture[]? WallVbWallVertices(LevelWallVertexBuffer vb);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "wallEdgeVertices")]
    private static extern ref VertexPositionColorTexture[]? WallVbEdgeVertices(LevelWallVertexBuffer vb);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "wallInnerVertices")]
    private static extern ref VertexPositionColor[]? WallVbInnerVertices(LevelWallVertexBuffer vb);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "vertexBuffers")]
    private static extern ref List<LevelWallVertexBuffer> LrVertexBuffers(LevelRenderer lr);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "level")]
    private static extern ref Level LrLevel(LevelRenderer lr);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "cullNone")]
    private static extern ref RasterizerState LrCullNone(LevelRenderer lr);

    [UnsafeAccessor(UnsafeAccessorKind.StaticField, Name = "wallEdgeEffect")]
    private static extern ref BasicEffect LrWallEdgeEffect(LevelRenderer? _);

    [UnsafeAccessor(UnsafeAccessorKind.StaticField, Name = "wallCenterEffect")]
    private static extern ref BasicEffect LrWallCenterEffect(LevelRenderer? _);

    [UnsafeAccessor(UnsafeAccessorKind.StaticField, Name = "wallInnerEffect")]
    private static extern ref BasicEffect LrWallInnerEffect(LevelRenderer? _);

    private static Func<object>? createConvexHullList;
    private static Action<object>? clearConvexHullList;
    private static Func<int>? getHullListsCount;
    private static Func<int, Submarine?>? getHullListSubmarine;
    private static Action<object, int, Vector2, float>? appendMatchingConvexHulls;
    private static Func<LightSource, bool>? lightHasOtherSubHulls;
    private static Action<SpriteBatch>? drawAllElectricalDischargers;
    private static Func<List<VertexPositionColor>, VertexPositionColor[]>? getShadowListItems;
    private static Func<List<VertexPositionTexture>, VertexPositionTexture[]>? getPenumbraListItems;

    private static System.Collections.IList? guiMessages;
    private static AccessTools.FieldRef<object, bool>? isWorldMessage;
    private static Func<byte>? guiGetSavingIndicatorAlpha;
    private static Action? guiClearUsedIndicatorAngles;
    private static Action<SpriteBatch>? guiDrawCursor;
    private static Func<MouseState>? playerInputGetMouseState;
    private static Func<MouseState>? playerInputGetOldMouseState;

    private static Type? sprayerType;
    private static Type? sonarType;
    private static Type? electricalDischargerType;

    internal readonly struct DamageableSortKey
    {
        public readonly float DrawDepth;
        public readonly int OriginalIndex;
        public readonly int PayloadIndex;

        public DamageableSortKey(float drawDepth, int originalIndex, int payloadIndex)
        {
            DrawDepth = drawDepth;
            OriginalIndex = originalIndex;
            PayloadIndex = payloadIndex;
        }
    }

    private sealed class DamageableSortKeyComparer : IComparer<DamageableSortKey>
    {
        public static readonly DamageableSortKeyComparer Instance = new();

        public int Compare(DamageableSortKey a, DamageableSortKey b)
        {
            // Exact parity with vanilla Submarine.DrawDamageable insertion sort:
            // descending by GetDrawDepth(), tie-breaking ascending by original index.
            int cmp = b.DrawDepth.CompareTo(a.DrawDepth);
            return cmp != 0 ? cmp : a.OriginalIndex.CompareTo(b.OriginalIndex);
        }
    }

    private sealed class LightPriorityDescComparer : IComparer<LightSource>
    {
        public static readonly LightPriorityDescComparer Instance = new();

        public int Compare(LightSource? a, LightSource? b)
        {
            if (ReferenceEquals(a, b)) { return 0; }
            if (a == null) { return 1; }
            if (b == null) { return -1; }
            return b.Priority.CompareTo(a.Priority);
        }
    }

    private sealed class LightRecalcTimeAscComparer : IComparer<LightSource>
    {
        public static readonly LightRecalcTimeAscComparer Instance = new();

        public int Compare(LightSource? a, LightSource? b)
        {
            if (ReferenceEquals(a, b)) { return 0; }
            if (a == null) { return -1; }
            if (b == null) { return 1; }
            return a.LastRecalculationTime.CompareTo(b.LastRecalculationTime);
        }
    }

    private static readonly List<MapEntity> bucketBackAll = new(512);
    private static readonly List<Structure> bucketBackStructNormal = new(256);
    private static readonly List<Structure> bucketBackStructBehindSubs = new(64);
    private static readonly List<MapEntity> bucketBackNonDeep = new(512);
    private static readonly List<MapEntity> bucketFrontAll = new(128);
    private static readonly List<Structure> bucketDamageableSorted = new(256);
    private static readonly List<Hull> bucketPaintedHulls = new(32);

    private static readonly List<Structure> damageableTempStructs = new(256);
    private static DamageableSortKey[] damageableSortKeys = Array.Empty<DamageableSortKey>();

    private static List<MapEntity>? bucketSourceList;
    private static int bucketSourceCount = -1;
    private static double bucketSourceCullTime = -1.0;
    private static bool bucketsValid;

    private sealed class CharCullMetrics
    {
        public int LimbCount = -1;
        public int LastRefreshFrame = -1000;
        public float SumLimbDiameters;
        public float MaxLimbDistPlusExtent;
        public float MaxLimbLightRange;
    }

    private static ConditionalWeakTable<Character, CharCullMetrics>? charCullMetrics;
    private static int visibilityFrameCounter;

    private static readonly List<Character> drawCharsNormalFirst = new(32);
    private static readonly List<Character> drawCharsDeformedFirst = new(16);
    private static readonly List<Character> drawCharsDeformedLast = new(16);
    private static readonly List<Character> drawCharsNormalLast = new(16);

    private static bool lastFrameHadLimbLights;
    private static readonly List<Character> lightObstructChars = new(32);
    private static readonly List<bool> lightObstructHasDeform = new(32);

    private static VertexPositionColor[] losShadowVertBuf = Array.Empty<VertexPositionColor>();
    private static VertexPositionTexture[] losPenumbraVertBuf = Array.Empty<VertexPositionTexture>();
    private static object? losHullsBufObj;

    private static int convexHullMutationVersion = 1;
    private static int loadedSubsPosVersion = 1;
    private static int lastLoadedSubsCount = -1;
    private static Submarine?[] cachedSubs = Array.Empty<Submarine?>();
    private static Vector2[] cachedSubPositions = Array.Empty<Vector2>();
    private static Vector2[] cachedSubHiddenPositions = Array.Empty<Vector2>();
    private static Rectangle[] cachedSubBorders = Array.Empty<Rectangle>();
    private static bool[] cachedSubHasNearbyOther = Array.Empty<bool>();

    private sealed class LightHullCache
    {
        public int HullMutationVersion = -1;
        public int LoadedSubsCount = -1;
        public int LoadedSubsPosVersion = -1;
        public Submarine? ParentSub;
        public Vector2 LightPos;
        public float TextureRange;
        public float Rotation;
        public float LastRecalcTime;
        public bool HadNoOtherSubHulls;
        public bool Valid;
    }

    private static ConditionalWeakTable<LightSource, LightHullCache>? lightHullCaches;

    private const int WallChunkTriangles = 512;
    private const int WallChunkVertices = WallChunkTriangles * 3;
    private const int MaxCoalescedWallRuns = 8;

    private readonly struct WallChunkAabb
    {
        public readonly float MinX;
        public readonly float MinY;
        public readonly float MaxX;
        public readonly float MaxY;
        public readonly int StartVertex;
        public readonly int PrimCount;

        public WallChunkAabb(float minX, float minY, float maxX, float maxY, int startVertex, int primCount)
        {
            MinX = minX;
            MinY = minY;
            MaxX = maxX;
            MaxY = maxY;
            StartVertex = startVertex;
            PrimCount = primCount;
        }
    }

    private sealed class WallSubBufferChunks
    {
        public float MinX;
        public float MinY;
        public float MaxX;
        public float MaxY;
        public int TotalPrims;
        public WallChunkAabb[] Chunks = Array.Empty<WallChunkAabb>();
    }

    private sealed class WallBufferBounds
    {
        public int InnerLen = -1;
        public int WallLen = -1;
        public int EdgeLen = -1;
        public float MinX;
        public float MinY;
        public float MaxX;
        public float MaxY;
        public WallSubBufferChunks? Inner;
        public WallSubBufferChunks? Wall;
        public WallSubBufferChunks? Edge;
    }

    private readonly struct VisibleHullDraw
    {
        public readonly Hull Hull;
        public readonly Rectangle Rect;

        public VisibleHullDraw(Hull hull, Rectangle rect)
        {
            Hull = hull;
            Rect = rect;
        }
    }

    private sealed class CachedWallAabb
    {
        public Vector2 BodyPos;
        public float BodyRot;
        public int FixtureCount = -1;
        public bool Empty;
        public float MinX;
        public float MinY;
        public float MaxX;
        public float MaxY;
    }

    private static ConditionalWeakTable<LevelWallVertexBuffer, WallBufferBounds>? wallBufferBoundsCache;
    private static ConditionalWeakTable<LevelWall, CachedWallAabb>? staticWallAabbCache;
    private static int lastLightSortHullVersion = -1;
    private static int lastLightSortSubsVersion = -1;
    private static readonly List<VisibleHullDraw> visibleHullsFlat = new(64);
    private static readonly HashSet<LightSource> excessShadowLights = new(64);
    private static bool inContiguousLightVolumeLoop;
    private static bool lightEffectAppliedInLoop;
    private static bool charVisUpdatedThisFrame;

    internal enum WaterCopySkipMode : int
    {
        None = 0,
        SkipCopyOnly = 1,
        SkipCopyAndAirParticles = 2
    }

    internal enum HudCacheAction
    {
        Bypass = 0,
        RenderAndComposite = 1,
        CompositeCached = 2
    }

    internal struct HudCacheDecisionInput
    {
        public bool Enabled;
        public bool PatchSafe;
        public bool IncompatibleModDetected;
        public bool IsGameScreen;
        public bool IsPaused;
        public bool DisableHud;
        public bool InputBlockingMenuOpen;
        public bool ScreenChanged;
        public bool HasModalMessageBox;
        public bool ShowPerfOrDebug;
        public bool HasWorldMessages;
        public bool IsSavingIndicatorVisible;
        public bool HasSpecialBlendItemHud;
        public bool HealthWindowOpen;
        public bool BackbufferBound;
        public bool HasValidRt;
        public int ViewportWidth;
        public int ViewportHeight;
        public SurfaceFormat BackbufferFormat;
        public long SimTickEpoch;
        public int MouseX;
        public int MouseY;
        public bool AnyMouseButtonDown;
        public int ScrollWheel;
        public int HorizontalScrollWheel;
        public bool AnyKeyboardKeyDown;
        public int KeyboardStateHash;
        public object? MouseOn;
        public bool HasKeyboardSubscriber;
        public bool ActiveDragOrResize;
        public float UiScale;
        public float HudScale;
        public bool ShowFps;
        public int RoundedFps;
        public Color ScreenOverlayColor;
        public bool ExplicitDirty;
    }

    internal struct HudCacheSnapshot
    {
        public bool Valid;
        public long SimTickEpoch;
        public int ViewportWidth;
        public int ViewportHeight;
        public SurfaceFormat BackbufferFormat;
        public int MouseX;
        public int MouseY;
        public int ScrollWheel;
        public int HorizontalScrollWheel;
        public int KeyboardStateHash;
        public object? MouseOn;
        public float UiScale;
        public float HudScale;
        public int RoundedFps;
        public Color ScreenOverlayColor;
    }

    internal enum HudBypassReason : byte
    {
        None = 0,
        Disabled,
        ExtPatch,
        IncompatMod,
        NotGameScreen,
        Paused,
        DisableHud,
        InputMenu,
        ScreenChanged,
        ModalBox,
        PerfOrDebug,
        WorldMessages,
        SavingIndicator,
        SpecialBlendItem,
        HealthWindow,
        NonBackbuffer,
        InvalidViewport,
        NullGraphics,
        PrevPrefixSkip,
        RtAllocFail,
        Count
    }

    private static readonly long[] hudBypassReasons = new long[(int)HudBypassReason.Count];
    private static bool hudCacheEnabled = true;
    private static bool incompatibleHudModDetected;
    private static string? incompatibleHudModName;
    private static string? guiDrawExternalBlocker;
    private static Action<Camera, SpriteBatch>? callOriginalGuiDraw;
    private static long simTickEpoch;
    private static bool hudCacheExplicitDirty = true;
    private static bool isRenderingHudCache;
    private static RenderTarget2D? hudCacheRt;
    private static BlendState? hudCompositeBlendState;
    private static HudCacheSnapshot hudCacheSnapshot;
    private static bool hudPreparedForFrame;
    private static int hudPreparedWidth;
    private static int hudPreparedHeight;
    private static bool hudDecisionHandledInGameScreen;

    internal static bool HudCacheEnabled => hudCacheEnabled;
    internal static bool IncompatibleHudModDetected => incompatibleHudModDetected;
    internal static string? IncompatibleHudModName => incompatibleHudModName;
    internal static bool CanFastGuiDraw => canFastGuiDraw;
    internal static bool GameScreenDrawTranspilerApplied => gameScreenDrawTranspilerApplied;
    internal static Action<Camera, SpriteBatch>? CallOriginalGuiDraw => callOriginalGuiDraw;

    private static MethodBase? trackedCullEntities;
    private static MethodBase? trackedDrawBack;
    private static MethodBase? trackedDrawFront;
    private static MethodBase? trackedDrawDamageable;
    private static MethodBase? trackedDrawPaintedColors;
    private static MethodBase? trackedDebugDrawVertices;
    private static MethodBase? trackedUpdateHighlights;
    private static MethodBase? trackedGetHullsInRange;
    private static MethodBase? trackedCheckConvexHulls;
    private static MethodBase? trackedDrawSpeechBubbles;
    private static MethodBase? trackedDrawWaterParticles;
    private static MethodBase? trackedGuiDraw;
    private static MethodBase? trackedRenderLightMap;
    private static MethodBase? trackedParticleDraw;
    private sealed class HullPaintCache
    {
        public int Version = -1;
        public List<BackgroundSection>? SectionsRef;
        public int SectionsCount = -1;
        public bool HasPaintedSection;
    }

    private static ConditionalWeakTable<Hull, HullPaintCache>? hullPaintCaches;
    private static int paintedSectionsVersion = 1;

    private static Effect? cachedDeformEffect;
    private static EffectParameter? deformParamTex;
    private static EffectParameter? deformParamTransform;
    private static EffectParameter? deformParamTint;
    private static EffectParameter? deformParamArray;
    private static EffectParameter? deformParamW;
    private static EffectParameter? deformParamH;
    private static EffectParameter? deformParamUvTL;
    private static EffectParameter? deformParamUvBR;
    private static Camera? lastDeformCam;
    private static Matrix lastDeformCamShaderTransform;
    private static Point lastDeformCamResolution;
    private static Matrix cachedDeformCamProj;
    private static bool lastDeformCamProjValid;
    private static bool lastDeformWasZero2x2;
    private static int lastDeformW = -1;
    private static int lastDeformH = -1;
    private static Texture2D? lastDeformTex;
    private static uint lastDeformTintPacked;
    private static bool lastDeformTintValid;
    private static Vector2 lastDeformUvTL;
    private static bool lastDeformUvTLValid;
    private static Vector2 lastDeformUvBR;
    private static bool lastDeformUvBRValid;

    private static MethodBase? trackedStructureDraw;
    private static MethodBase? trackedStructureDrawDamage;
    private static MethodBase? trackedRenderWalls;
    private static MethodBase? trackedLosMethod;
    private static MethodBase? trackedDrawMapMethod;
    private static MethodBase? trackedLomDrawObjects;
    private static MethodBase? trackedDeformDraw;
    private static MethodBase? trackedDeformReset;
    private static MethodBase? trackedGetDrawDepth;
    private static MethodBase? trackedDrawLightVolume;

    private static Harmony? activeHarmony;
    private static WeakReference<MethodBase>? patchedNoHaloRenderLightMap;
    private static bool noHaloFastActive;
    private static bool noHaloHasPostfixes;
    private static bool noHaloProbedThisRound;

    private static Func<bool>? dhdIsDrawIdle;
    private static Func<Structure?, bool>? dhdIsStructureDrawIdle;
    private static WeakReference<Assembly>? dhdBoundAssembly;
    private static bool dhdProbedThisRound;

    private static readonly int WaterCopyDrawWMask =
        BuildParticleQueryMask(inWater: true, inSub: true, ParticleBlendState.AlphaBlend, background: false);
    private static readonly int WaterCopyAirMask =
        BuildParticleQueryMask(inWater: false, inSub: null, ParticleBlendState.AlphaBlend, background: false) |
        BuildParticleQueryMask(inWater: false, inSub: null, ParticleBlendState.Additive, background: false);
    private static readonly int WaterCopyNeededMask = WaterCopyDrawWMask | WaterCopyAirMask;
    private static int particleBucketMask;
    private static int particleVisibleBucketMask;
    private static bool hasWaterVisibleParticle;
    private static bool lastScannedHasCamera;
    private static Rectangle lastScannedWorldView;
    private static bool particleBucketMaskValid;
    private static ParticleManager? lastScannedParticleManager;
    private static int lastScannedParticleCount = -1;
    private static bool skipWaterCopyThisFrame;

    private static Matrix cachedHullWaterTransform;
    private static bool cachedHullWaterTransformValid;

    private static bool canFastSubmarineDraw;
    private static bool canFastDebugDrawVertices;
    private static bool canFastUpdateHighlights;
    private static bool canFastGetHullsInRange;
    private static bool canFastCheckConvexHulls;
    private static bool canFastSpeechBubbles;
    private static bool canFastWaterParticles;
    private static bool canFastGuiDraw;
    private static bool canFastParticleDraw;
    private static bool canFastDrawMap;
    private static bool canSkipWaterCopyParticleDraw;
    private static bool canFastRenderWalls;
    private static bool canFastRenderLightMap;
    private static bool renderLightMapHasPostfixes;
    private static bool canSkipDeadNullRt;
    private static bool canFastLomDrawObjects;
    private static bool canFastDeformDraw;
    private static bool canFastDeformReset;
    private static bool canFastGetDrawDepth;
    private static bool canBatchShadowLights;
    private static bool canSkipStructureDrawDamage;

    private static bool gameScreenDrawTranspilerApplied;
    private static bool gameScreenDrawMapTranspilerApplied;
    private static bool lightManagerRenderTranspilerApplied;
    private static bool lightManagerLosTranspilerApplied;
    internal static bool LosNullRtTranspilerApplied { get; private set; }
    internal static bool DrawMapNullRtTranspilerApplied { get; private set; }
    internal static bool WaterCopySplitSkipApplied { get; private set; }
    private static bool hullUpdateVerticesTranspilerApplied;
    private static bool lightVolumeTranspilerApplied;
    internal static bool LightSpriteDrawTranspilerApplied { get; private set; }

    internal static long SubBucketRebuilds;
    internal static long SubBucketDrawHits;
    internal static long CoarseCulledCharacters;
    internal static long SkippedEmptyLimbLightPasses;
    internal static long SkippedEmptyDeformLightPasses;
    internal static long SkippedHighlightPasses;
    internal static long SkippedDebugDrawVertices;
    internal static long CachedLightHullChecks;
    internal static long ZeroAllocLosPasses;
    internal static long SkippedGrainPasses;
    internal static long SkippedEmptySpeechBubbles;
    internal static long FastWaterParticleDraws;
    internal static long SkippedEmptyParticleDraws;
    internal static long SkippedWaterRtCopies;
    internal static long SkippedDhdStructureDraws;
    internal static long NoHaloFastLightFrames;
    internal static long CulledWallBuffers;
    internal static long CulledWallChunks;
    internal static long SkippedLightPrioritySorts;
    internal static long SkippedLightEffectApplies;
    internal static long SkippedDeadNullRenderTargets;
    internal static long CulledLevelObjects;
    internal static long FastDeformDraws;
    internal static long SkippedDeformArrayUploads;
    internal static long SkippedCleanPaintedHulls;
    internal static long SkippedDeepDamageableStructures;
    internal static long HudCacheHits;
    internal static long HudCacheMisses;
    internal static long HudCacheBypasses;
    internal static long HudCacheRefreshTicks;
    internal static long HudCacheRefreshCalls;

    private static bool patched;
    private static int patchedCount;

    public string Name => "ClientDrawMapAndHudCacheOpt";
    public int PatchedCount => patchedCount;
    public bool IncludeInProfilerSummary(bool isSkipped) => true;

    internal static void NotifySimTick()
    {
        simTickEpoch++;
    }

    internal static void SetHudCacheEnabled(bool enable)
    {
        hudCacheEnabled = enable;
        hudCacheExplicitDirty = true;
        hudCacheSnapshot.Valid = false;
        if (!enable)
        {
            hudPreparedForFrame = false;
            hudPreparedWidth = 0;
            hudPreparedHeight = 0;
            DisposeHudCacheRt();
        }
    }

    private static void ReleaseHudCacheRt()
    {
        RenderTarget2D? rt = hudCacheRt;
        hudCacheRt = null;
        if (rt != null)
        {
            try
            {
                if (!rt.IsDisposed) { rt.Dispose(); }
            }
            catch { }
        }
    }

    private static void DisposeHudCacheRt()
    {
        ReleaseHudCacheRt();
        hudCacheSnapshot.Valid = false;
        hudCacheSnapshot.MouseOn = null;
    }

    private static Action<Camera, SpriteBatch>? TryCreateOriginalGuiDrawDelegate(MethodInfo mGuiDraw)
    {
        try
        {
            MethodInfo? mGetPatcher = typeof(Harmony).Assembly
                .GetType("HarmonyLib.Public.Patching.PatchManager")
                ?.GetMethod("GetMethodPatcher", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(MethodBase) }, null);
            object? patcher = mGetPatcher?.Invoke(null, new object[] { mGuiDraw });
            if (patcher == null) { return null; }

            MethodInfo? mCopyOriginal = patcher.GetType().GetMethod("CopyOriginal", BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null);
            object? dmd = mCopyOriginal?.Invoke(patcher, null);
            if (dmd == null) { return null; }

            try
            {
                MethodInfo? mGenerate = dmd.GetType().GetMethod("Generate", BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null);
                if (mGenerate?.Invoke(dmd, null) is MethodInfo generated)
                {
                    return (Action<Camera, SpriteBatch>)generated.CreateDelegate(typeof(Action<Camera, SpriteBatch>));
                }
            }
            finally
            {
                (dmd as IDisposable)?.Dispose();
            }
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.LogWarning($"ClientDrawMapAndHudCacheOpt original GUI.Draw delegate bind failed: {ex.Message}");
        }
        return null;
    }

    internal static bool IsIncompatibleModName(string? name)
    {
        if (string.IsNullOrEmpty(name)) { return false; }
        return name.Contains("Barotrauma3D", StringComparison.OrdinalIgnoreCase)
            || name.Contains("PerformanceEnhancement", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Performance Enhancement", StringComparison.OrdinalIgnoreCase)
            || name.Contains("3618710101", StringComparison.Ordinal);
    }

    private static void RefreshIncompatibleHudModDetection()
    {
        incompatibleHudModDetected = false;
        incompatibleHudModName = null;

        try
        {
            Assembly[] loaded = AppDomain.CurrentDomain.GetAssemblies();
            for (int i = 0; i < loaded.Length; i++)
            {
                string? asmName = loaded[i].GetName().Name;
                if (IsIncompatibleModName(asmName))
                {
                    incompatibleHudModDetected = true;
                    incompatibleHudModName = asmName;
                    return;
                }
            }
        }
        catch { }

        try
        {
            IReadOnlyList<RegularPackage>? regular = ContentPackageManager.EnabledPackages.Regular;
            if (regular != null)
            {
                for (int i = 0; i < regular.Count; i++)
                {
                    RegularPackage pkg = regular[i];
                    if (pkg == null) { continue; }
                    if (IsIncompatibleModName(pkg.Name) || IsIncompatibleModName(pkg.Dir))
                    {
                        incompatibleHudModDetected = true;
                        incompatibleHudModName = pkg.Name;
                        return;
                    }
                }
            }
        }
        catch { }
    }

    private static void RefreshExternalPatchSafety()
    {
        canFastSubmarineDraw = PatchSafety.HasOnlyKnownPatches(trackedCullEntities, PatchAllow.LuaCs)
            && PatchSafety.HasOnlyKnownPatches(trackedDrawBack, PatchAllow.LuaCs)
            && PatchSafety.HasOnlyKnownPatches(trackedDrawFront, PatchAllow.LuaCs)
            && PatchSafety.HasOnlyKnownPatches(trackedDrawDamageable, PatchAllow.LuaCs)
            && PatchSafety.HasOnlyKnownPatches(trackedDrawPaintedColors, PatchAllow.LuaCs);
        canFastDebugDrawVertices = PatchSafety.HasOnlyKnownPatches(trackedDebugDrawVertices, PatchAllow.LuaCs);
        canFastUpdateHighlights = PatchSafety.HasOnlyKnownPatches(trackedUpdateHighlights, PatchAllow.LuaCs);
        canFastGetHullsInRange = PatchSafety.HasOnlyKnownPatches(trackedGetHullsInRange, PatchAllow.LuaCs);
        canFastCheckConvexHulls = PatchSafety.HasOnlyKnownPatches(trackedCheckConvexHulls, PatchAllow.LuaCs);
        canFastSpeechBubbles = PatchSafety.HasOnlyKnownPatches(trackedDrawSpeechBubbles, PatchAllow.LuaCs);
        canFastWaterParticles = PatchSafety.HasOnlyKnownPatches(trackedDrawWaterParticles, PatchAllow.LuaCs);
        canFastGuiDraw = PatchSafety.HasOnlyKnownPatches(
            trackedGuiDraw,
            callOriginalGuiDraw != null ? (PatchAllow.LuaCs | PatchAllow.SoundproofWalls) : PatchAllow.LuaCs,
            out guiDrawExternalBlocker);
        canFastParticleDraw = PatchSafety.HasOnlyKnownPatches(trackedParticleDraw, PatchAllow.LuaCs);
        canFastDrawMap = PatchSafety.HasOnlyKnownPatches(trackedDrawMapMethod, PatchAllow.LuaCs | PatchAllow.BaroTurboTranspilers);
        canSkipWaterCopyParticleDraw = canFastDrawMap
            && PatchSafety.HasOnlyKnownPatches(trackedParticleDraw, PatchAllow.None);
        canFastRenderWalls = PatchSafety.HasOnlyKnownPatches(trackedRenderWalls, PatchAllow.LuaCs);
        canFastRenderLightMap = PatchSafety.HasOnlyKnownPatches(trackedRenderLightMap, PatchAllow.LuaCs | PatchAllow.BaroTurboTranspilers);
        canSkipDeadNullRt = canFastDrawMap
            && PatchSafety.HasOnlyKnownPatches(trackedLosMethod, PatchAllow.LuaCs | PatchAllow.BaroTurboTranspilers);
        canFastLomDrawObjects = PatchSafety.HasOnlyKnownPatches(trackedLomDrawObjects, PatchAllow.LuaCs);
        canFastDeformDraw = PatchSafety.HasOnlyKnownPatches(trackedDeformDraw, PatchAllow.LuaCs);
        canFastDeformReset = PatchSafety.HasOnlyKnownPatches(trackedDeformReset, PatchAllow.LuaCs);
        canFastGetDrawDepth = PatchSafety.HasOnlyKnownPatches(trackedGetDrawDepth, PatchAllow.LuaCs);
        canBatchShadowLights = PatchSafety.HasOnlyKnownPatches(trackedDrawLightVolume, PatchAllow.LuaCs | PatchAllow.BaroTurboTranspilers);
        canSkipStructureDrawDamage = PatchSafety.HasOnlyKnownPatches(trackedStructureDrawDamage, PatchAllow.LuaCs)
            && PatchSafety.HasOnlyKnownPatches(trackedStructureDraw, PatchAllow.LuaCs | PatchAllow.BaroTurboTranspilers);
        Patches? lmInfo = trackedRenderLightMap != null ? Harmony.GetPatchInfo(trackedRenderLightMap) : null;
        renderLightMapHasPostfixes = lmInfo != null && lmInfo.Postfixes.Count > 0;
        RefreshIncompatibleHudModDetection();
    }

    private static void InitInternalBaroHelpers()
    {
        Assembly baroAsm = typeof(GameMain).Assembly;

        Type? convexHullType = baroAsm.GetType("Barotrauma.Lights.ConvexHull");
        Type? convexHullListType = baroAsm.GetType("Barotrauma.Lights.ConvexHullList");
        if (convexHullType != null && convexHullListType != null)
        {
            Type listOfHull = typeof(List<>).MakeGenericType(convexHullType);
            Type listOfHullList = typeof(List<>).MakeGenericType(convexHullListType);
            FieldInfo? fHullLists = convexHullType.GetField("HullLists", AF);
            FieldInfo? fSub = convexHullListType.GetField("Submarine", AF);
            FieldInfo? fList = convexHullListType.GetField("List", AF);
            MethodInfo? mGetBoundingBox = convexHullType.GetProperty("BoundingBox", AF)?.GetGetMethod(true);
            MethodInfo? mCircleIntersectsRect = typeof(MathUtils).GetMethod(
                nameof(MathUtils.CircleIntersectsRectangle),
                AF,
                null,
                new[] { typeof(Vector2), typeof(float), typeof(Rectangle) },
                null);

            ConstructorInfo? listCtor = listOfHull.GetConstructor(new[] { typeof(int) });
            MethodInfo? listClear = listOfHull.GetMethod("Clear", Type.EmptyTypes);
            MethodInfo? listGetCount = listOfHull.GetProperty("Count")?.GetGetMethod();
            MethodInfo? listGetItem = listOfHull.GetProperty("Item")?.GetGetMethod();
            MethodInfo? listAdd = listOfHull.GetMethod("Add", new[] { convexHullType });

            MethodInfo? hullListsCount = listOfHullList.GetProperty("Count")?.GetGetMethod();
            MethodInfo? hullListsGetItem = listOfHullList.GetProperty("Item")?.GetGetMethod();

            if (fHullLists != null && fSub != null && fList != null && mGetBoundingBox != null && mCircleIntersectsRect != null
                && listCtor != null && listClear != null && listGetCount != null && listGetItem != null && listAdd != null
                && hullListsCount != null && hullListsGetItem != null)
            {
                {
                    var dm = new DynamicMethod("BaroTurbo_CreateConvexHullList", typeof(object), Type.EmptyTypes, convexHullType, skipVisibility: true);
                    ILGenerator il = dm.GetILGenerator();
                    il.Emit(OpCodes.Ldc_I4, 64);
                    il.Emit(OpCodes.Newobj, listCtor);
                    il.Emit(OpCodes.Ret);
                    createConvexHullList = (Func<object>)dm.CreateDelegate(typeof(Func<object>));
                }

                {
                    var dm = new DynamicMethod("BaroTurbo_ClearConvexHullList", typeof(void), new[] { typeof(object) }, convexHullType, skipVisibility: true);
                    ILGenerator il = dm.GetILGenerator();
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Castclass, listOfHull);
                    il.Emit(OpCodes.Callvirt, listClear);
                    il.Emit(OpCodes.Ret);
                    clearConvexHullList = (Action<object>)dm.CreateDelegate(typeof(Action<object>));
                }

                {
                    var dm = new DynamicMethod("BaroTurbo_GetHullListsCount", typeof(int), Type.EmptyTypes, convexHullType, skipVisibility: true);
                    ILGenerator il = dm.GetILGenerator();
                    il.Emit(OpCodes.Ldsfld, fHullLists);
                    il.Emit(OpCodes.Callvirt, hullListsCount);
                    il.Emit(OpCodes.Ret);
                    getHullListsCount = (Func<int>)dm.CreateDelegate(typeof(Func<int>));
                }

                {
                    var dm = new DynamicMethod("BaroTurbo_GetHullListSub", typeof(Submarine), new[] { typeof(int) }, convexHullType, skipVisibility: true);
                    ILGenerator il = dm.GetILGenerator();
                    il.Emit(OpCodes.Ldsfld, fHullLists);
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Callvirt, hullListsGetItem);
                    il.Emit(OpCodes.Ldfld, fSub);
                    il.Emit(OpCodes.Ret);
                    getHullListSubmarine = (Func<int, Submarine?>)dm.CreateDelegate(typeof(Func<int, Submarine?>));
                }

                {
                    var dm = new DynamicMethod(
                        "BaroTurbo_AppendMatchingConvexHulls",
                        typeof(void),
                        new[] { typeof(object), typeof(int), typeof(Vector2), typeof(float) },
                        convexHullType,
                        skipVisibility: true);
                    ILGenerator il = dm.GetILGenerator();
                    LocalBuilder locDst = il.DeclareLocal(listOfHull);
                    LocalBuilder locSrc = il.DeclareLocal(listOfHull);
                    LocalBuilder locCount = il.DeclareLocal(typeof(int));
                    LocalBuilder locI = il.DeclareLocal(typeof(int));
                    LocalBuilder locCh = il.DeclareLocal(convexHullType);

                    Label lblCond = il.DefineLabel();
                    Label lblBody = il.DefineLabel();
                    Label lblNext = il.DefineLabel();

                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Castclass, listOfHull);
                    il.Emit(OpCodes.Stloc, locDst);

                    il.Emit(OpCodes.Ldsfld, fHullLists);
                    il.Emit(OpCodes.Ldarg_1);
                    il.Emit(OpCodes.Callvirt, hullListsGetItem);
                    il.Emit(OpCodes.Ldfld, fList);
                    il.Emit(OpCodes.Stloc, locSrc);

                    il.Emit(OpCodes.Ldloc, locSrc);
                    il.Emit(OpCodes.Callvirt, listGetCount);
                    il.Emit(OpCodes.Stloc, locCount);

                    il.Emit(OpCodes.Ldc_I4_0);
                    il.Emit(OpCodes.Stloc, locI);
                    il.Emit(OpCodes.Br, lblCond);

                    il.MarkLabel(lblBody);
                    il.Emit(OpCodes.Ldloc, locSrc);
                    il.Emit(OpCodes.Ldloc, locI);
                    il.Emit(OpCodes.Callvirt, listGetItem);
                    il.Emit(OpCodes.Stloc, locCh);

                    il.Emit(OpCodes.Ldarg_2);
                    il.Emit(OpCodes.Ldarg_3);
                    il.Emit(OpCodes.Ldloc, locCh);
                    il.Emit(OpCodes.Callvirt, mGetBoundingBox);
                    il.Emit(OpCodes.Call, mCircleIntersectsRect);
                    il.Emit(OpCodes.Brfalse, lblNext);

                    il.Emit(OpCodes.Ldloc, locDst);
                    il.Emit(OpCodes.Ldloc, locCh);
                    il.Emit(OpCodes.Callvirt, listAdd);

                    il.MarkLabel(lblNext);
                    il.Emit(OpCodes.Ldloc, locI);
                    il.Emit(OpCodes.Ldc_I4_1);
                    il.Emit(OpCodes.Add);
                    il.Emit(OpCodes.Stloc, locI);

                    il.MarkLabel(lblCond);
                    il.Emit(OpCodes.Ldloc, locI);
                    il.Emit(OpCodes.Ldloc, locCount);
                    il.Emit(OpCodes.Blt, lblBody);
                    il.Emit(OpCodes.Ret);

                    appendMatchingConvexHulls = (Action<object, int, Vector2, float>)dm.CreateDelegate(typeof(Action<object, int, Vector2, float>));
                }

                FieldInfo? fLightChInRange = typeof(LightSource).GetField("convexHullsInRange", AF);
                FieldInfo? fLightParentSub = typeof(LightSource).GetField(nameof(LightSource.ParentSub), AF);
                if (fLightChInRange != null && fLightParentSub != null)
                {
                    var dm = new DynamicMethod(
                        "BaroTurbo_LightHasOtherSubHulls",
                        typeof(bool),
                        new[] { typeof(LightSource) },
                        convexHullType,
                        skipVisibility: true);
                    ILGenerator il = dm.GetILGenerator();
                    LocalBuilder locList = il.DeclareLocal(listOfHullList);
                    LocalBuilder locCount = il.DeclareLocal(typeof(int));
                    LocalBuilder locI = il.DeclareLocal(typeof(int));
                    LocalBuilder locParent = il.DeclareLocal(typeof(Submarine));
                    LocalBuilder locEntry = il.DeclareLocal(convexHullListType);

                    Label lblCond = il.DefineLabel();
                    Label lblBody = il.DefineLabel();
                    Label lblNext = il.DefineLabel();

                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Ldfld, fLightChInRange);
                    il.Emit(OpCodes.Stloc, locList);

                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Ldfld, fLightParentSub);
                    il.Emit(OpCodes.Stloc, locParent);

                    il.Emit(OpCodes.Ldloc, locList);
                    il.Emit(OpCodes.Callvirt, hullListsCount);
                    il.Emit(OpCodes.Stloc, locCount);

                    il.Emit(OpCodes.Ldc_I4_0);
                    il.Emit(OpCodes.Stloc, locI);
                    il.Emit(OpCodes.Br, lblCond);

                    il.MarkLabel(lblBody);
                    il.Emit(OpCodes.Ldloc, locList);
                    il.Emit(OpCodes.Ldloc, locI);
                    il.Emit(OpCodes.Callvirt, hullListsGetItem);
                    il.Emit(OpCodes.Stloc, locEntry);

                    il.Emit(OpCodes.Ldloc, locEntry);
                    il.Emit(OpCodes.Ldfld, fSub);
                    il.Emit(OpCodes.Ldloc, locParent);
                    il.Emit(OpCodes.Beq, lblNext);

                    il.Emit(OpCodes.Ldloc, locEntry);
                    il.Emit(OpCodes.Ldfld, fList);
                    il.Emit(OpCodes.Callvirt, listGetCount);
                    il.Emit(OpCodes.Ldc_I4_0);
                    il.Emit(OpCodes.Ble, lblNext);

                    il.Emit(OpCodes.Ldc_I4_1);
                    il.Emit(OpCodes.Ret);

                    il.MarkLabel(lblNext);
                    il.Emit(OpCodes.Ldloc, locI);
                    il.Emit(OpCodes.Ldc_I4_1);
                    il.Emit(OpCodes.Add);
                    il.Emit(OpCodes.Stloc, locI);

                    il.MarkLabel(lblCond);
                    il.Emit(OpCodes.Ldloc, locI);
                    il.Emit(OpCodes.Ldloc, locCount);
                    il.Emit(OpCodes.Blt, lblBody);

                    il.Emit(OpCodes.Ldc_I4_0);
                    il.Emit(OpCodes.Ret);

                    lightHasOtherSubHulls = (Func<LightSource, bool>)dm.CreateDelegate(typeof(Func<LightSource, bool>));
                }
            }
        }

        // GUI static-class private accessors (C# forbids static classes as [UnsafeAccessor] params)
        Type guiType = typeof(GUI);
        FieldInfo? fGuiMessages = guiType.GetField("messages", AF);
        guiMessages = fGuiMessages?.GetValue(null) as System.Collections.IList;
        isWorldMessage = fGuiMessages == null ? null : AccessTools.FieldRefAccess<bool>(fGuiMessages.FieldType.GetGenericArguments()[0], "WorldSpace");

        FieldInfo? fSavingColor = guiType.GetField("savingIndicatorColor", AF);
        MethodInfo? mColorGetA = typeof(Color).GetProperty(nameof(Color.A))?.GetGetMethod();
        if (fSavingColor != null && mColorGetA != null)
        {
            var dm = new DynamicMethod("BaroTurbo_GuiSavingAlpha", typeof(byte), Type.EmptyTypes, guiType, skipVisibility: true);
            ILGenerator il = dm.GetILGenerator();
            il.Emit(OpCodes.Ldsflda, fSavingColor);
            il.Emit(OpCodes.Call, mColorGetA);
            il.Emit(OpCodes.Ret);
            guiGetSavingIndicatorAlpha = (Func<byte>)dm.CreateDelegate(typeof(Func<byte>));
        }

        FieldInfo? fUsedAngles = guiType.GetField("usedIndicatorAngles", AF);
        if (fUsedAngles != null)
        {
            MethodInfo? mClear = fUsedAngles.FieldType.GetMethod("Clear", Type.EmptyTypes);
            if (mClear != null)
            {
                var dm = new DynamicMethod("BaroTurbo_GuiClearAngles", typeof(void), Type.EmptyTypes, guiType, skipVisibility: true);
                ILGenerator il = dm.GetILGenerator();
                il.Emit(OpCodes.Ldsfld, fUsedAngles);
                il.Emit(OpCodes.Callvirt, mClear);
                il.Emit(OpCodes.Ret);
                guiClearUsedIndicatorAngles = (Action)dm.CreateDelegate(typeof(Action));
            }
        }

        MethodInfo? mDrawCursor = guiType.GetMethod("DrawCursor", AF, null, new[] { typeof(SpriteBatch) }, null);
        if (mDrawCursor != null)
        {
            var dm = new DynamicMethod("BaroTurbo_GuiDrawCursor", typeof(void), new[] { typeof(SpriteBatch) }, guiType, skipVisibility: true);
            ILGenerator il = dm.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Call, mDrawCursor);
            il.Emit(OpCodes.Ret);
            guiDrawCursor = (Action<SpriteBatch>)dm.CreateDelegate(typeof(Action<SpriteBatch>));
        }

        FieldInfo? fMouseState = typeof(PlayerInput).GetField("mouseState", AF);
        if (fMouseState != null)
        {
            var dm = new DynamicMethod("BaroTurbo_GetMouseState", typeof(MouseState), Type.EmptyTypes, typeof(PlayerInput), skipVisibility: true);
            ILGenerator il = dm.GetILGenerator();
            il.Emit(OpCodes.Ldsfld, fMouseState);
            il.Emit(OpCodes.Ret);
            playerInputGetMouseState = (Func<MouseState>)dm.CreateDelegate(typeof(Func<MouseState>));
        }

        FieldInfo? fOldMouseState = typeof(PlayerInput).GetField("oldMouseState", AF);
        if (fOldMouseState != null)
        {
            var dm = new DynamicMethod("BaroTurbo_GetOldMouseState", typeof(MouseState), Type.EmptyTypes, typeof(PlayerInput), skipVisibility: true);
            ILGenerator il = dm.GetILGenerator();
            il.Emit(OpCodes.Ldsfld, fOldMouseState);
            il.Emit(OpCodes.Ret);
            playerInputGetOldMouseState = (Func<MouseState>)dm.CreateDelegate(typeof(Func<MouseState>));
        }

        sprayerType = baroAsm.GetType("Barotrauma.Items.Components.Sprayer");
        sonarType = baroAsm.GetType("Barotrauma.Items.Components.Sonar");
        electricalDischargerType = baroAsm.GetType("Barotrauma.Items.Components.ElectricalDischarger");

        if (electricalDischargerType != null)
        {
            MethodInfo? mGetList = electricalDischargerType.GetProperty("List", AF)?.GetGetMethod(true);
            MethodInfo? mDrawElec = electricalDischargerType.GetMethod("DrawElectricity", AF, null, new[] { typeof(SpriteBatch) }, null);
            if (mGetList != null && mDrawElec != null)
            {
                Type enumInterface = typeof(IEnumerable<>).MakeGenericType(electricalDischargerType);
                Type enumeratorInterface = typeof(IEnumerator<>).MakeGenericType(electricalDischargerType);
                MethodInfo? mGetEnum = enumInterface.GetMethod("GetEnumerator", Type.EmptyTypes);
                MethodInfo? mMoveNext = typeof(System.Collections.IEnumerator).GetMethod("MoveNext", Type.EmptyTypes);
                MethodInfo? mCurrent = enumeratorInterface.GetProperty("Current")?.GetGetMethod();
                MethodInfo? mDispose = typeof(IDisposable).GetMethod("Dispose", Type.EmptyTypes);
                if (mGetEnum != null && mMoveNext != null && mCurrent != null && mDispose != null &&
                    enumInterface.IsAssignableFrom(mGetList.ReturnType))
                {
                    var dm = new DynamicMethod(
                        "BaroTurbo_DrawAllElectricalDischargers",
                        typeof(void),
                        new[] { typeof(SpriteBatch) },
                        electricalDischargerType,
                        skipVisibility: true);
                    ILGenerator il = dm.GetILGenerator();
                    LocalBuilder locEnum = il.DeclareLocal(enumeratorInterface);
                    Label lblLoop = il.DefineLabel();
                    Label lblCond = il.DefineLabel();
                    Label lblEndFinally = il.DefineLabel();
                    Label lblDone = il.DefineLabel();

                    il.Emit(OpCodes.Call, mGetList);
                    il.Emit(OpCodes.Callvirt, mGetEnum);
                    il.Emit(OpCodes.Stloc, locEnum);
                    il.BeginExceptionBlock();
                    il.Emit(OpCodes.Br, lblCond);
                    il.MarkLabel(lblLoop);
                    il.Emit(OpCodes.Ldloc, locEnum);
                    il.Emit(OpCodes.Callvirt, mCurrent);
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Callvirt, mDrawElec);
                    il.MarkLabel(lblCond);
                    il.Emit(OpCodes.Ldloc, locEnum);
                    il.Emit(OpCodes.Callvirt, mMoveNext);
                    il.Emit(OpCodes.Brtrue, lblLoop);
                    il.Emit(OpCodes.Leave, lblDone);
                    il.BeginFinallyBlock();
                    il.Emit(OpCodes.Ldloc, locEnum);
                    il.Emit(OpCodes.Brfalse, lblEndFinally);
                    il.Emit(OpCodes.Ldloc, locEnum);
                    il.Emit(OpCodes.Callvirt, mDispose);
                    il.MarkLabel(lblEndFinally);
                    il.EndExceptionBlock();
                    il.MarkLabel(lblDone);
                    il.Emit(OpCodes.Ret);
                    drawAllElectricalDischargers = (Action<SpriteBatch>)dm.CreateDelegate(typeof(Action<SpriteBatch>));
                }
            }
        }

        FieldInfo? fShadowItems = typeof(List<VertexPositionColor>).GetField("_items", AF);
        if (fShadowItems != null && fShadowItems.FieldType == typeof(VertexPositionColor[]))
        {
            var dm = new DynamicMethod(
                "BaroTurbo_GetShadowListItems",
                typeof(VertexPositionColor[]),
                new[] { typeof(List<VertexPositionColor>) },
                typeof(List<VertexPositionColor>),
                skipVisibility: true);
            ILGenerator il = dm.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldfld, fShadowItems);
            il.Emit(OpCodes.Ret);
            getShadowListItems = (Func<List<VertexPositionColor>, VertexPositionColor[]>)dm.CreateDelegate(typeof(Func<List<VertexPositionColor>, VertexPositionColor[]>));
        }

        FieldInfo? fPenumbraItems = typeof(List<VertexPositionTexture>).GetField("_items", AF);
        if (fPenumbraItems != null && fPenumbraItems.FieldType == typeof(VertexPositionTexture[]))
        {
            var dm = new DynamicMethod(
                "BaroTurbo_GetPenumbraListItems",
                typeof(VertexPositionTexture[]),
                new[] { typeof(List<VertexPositionTexture>) },
                typeof(List<VertexPositionTexture>),
                skipVisibility: true);
            ILGenerator il = dm.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldfld, fPenumbraItems);
            il.Emit(OpCodes.Ret);
            getPenumbraListItems = (Func<List<VertexPositionTexture>, VertexPositionTexture[]>)dm.CreateDelegate(typeof(Func<List<VertexPositionTexture>, VertexPositionTexture[]>));
        }
    }

    public void Apply(Harmony harmony)
    {
        if (patched) { return; }
        int count = 0;

        try
        {
            activeHarmony = harmony;
            charCullMetrics = new ConditionalWeakTable<Character, CharCullMetrics>();
            lightHullCaches = new ConditionalWeakTable<LightSource, LightHullCache>();
            wallBufferBoundsCache = new ConditionalWeakTable<LevelWallVertexBuffer, WallBufferBounds>();
            staticWallAabbCache = new ConditionalWeakTable<LevelWall, CachedWallAabb>();
            hullPaintCaches = new ConditionalWeakTable<Hull, HullPaintCache>();
            InitInternalBaroHelpers();

            {
                MethodInfo? mCull = typeof(Submarine).GetMethod(nameof(Submarine.CullEntities), AF, null, new[] { typeof(Camera) }, null);
                MethodInfo? mForceRem = typeof(Submarine).GetMethod(nameof(Submarine.ForceRemoveFromVisibleEntities), AF, null, new[] { typeof(MapEntity) }, null);
                MethodInfo? mDrawBack = typeof(Submarine).GetMethod(nameof(Submarine.DrawBack), AF, null, new[] { typeof(SpriteBatch), typeof(bool), typeof(Predicate<MapEntity>) }, null);
                MethodInfo? mDrawFront = typeof(Submarine).GetMethod(nameof(Submarine.DrawFront), AF, null, new[] { typeof(SpriteBatch), typeof(bool), typeof(Predicate<MapEntity>) }, null);
                MethodInfo? mDrawDmg = typeof(Submarine).GetMethod(nameof(Submarine.DrawDamageable), AF, null, new[] { typeof(SpriteBatch), typeof(Effect), typeof(bool), typeof(Predicate<MapEntity>) }, null);
                MethodInfo? mDrawPaint = typeof(Submarine).GetMethod(nameof(Submarine.DrawPaintedColors), AF, null, new[] { typeof(SpriteBatch), typeof(bool), typeof(Predicate<MapEntity>), typeof(float) }, null);
                MethodInfo? mSetForceOver = typeof(Item).GetProperty(nameof(Item.ForceDrawOverWater), AF)?.GetSetMethod(true);

                if (mCull != null && mDrawBack != null && mDrawFront != null && mDrawDmg != null && mDrawPaint != null)
                {
                    trackedCullEntities = mCull;
                    trackedDrawBack = mDrawBack;
                    trackedDrawFront = mDrawFront;
                    trackedDrawDamageable = mDrawDmg;
                    trackedDrawPaintedColors = mDrawPaint;

                    harmony.Patch(
                        mCull,
                        prefix: new HarmonyMethod(typeof(ClientDrawMapAndHudCacheOpt), nameof(Pre_Submarine_CullEntities)),
                        postfix: new HarmonyMethod(typeof(ClientDrawMapAndHudCacheOpt), nameof(Post_Submarine_CullEntities)));
                    harmony.Patch(mDrawBack, prefix: new HarmonyMethod(typeof(ClientDrawMapAndHudCacheOpt), nameof(Pre_Submarine_DrawBack)) { priority = Priority.Last });
                    harmony.Patch(mDrawFront, prefix: new HarmonyMethod(typeof(ClientDrawMapAndHudCacheOpt), nameof(Pre_Submarine_DrawFront)) { priority = Priority.Last });
                    harmony.Patch(mDrawDmg, prefix: new HarmonyMethod(typeof(ClientDrawMapAndHudCacheOpt), nameof(Pre_Submarine_DrawDamageable)) { priority = Priority.Last });
                    harmony.Patch(mDrawPaint, prefix: new HarmonyMethod(typeof(ClientDrawMapAndHudCacheOpt), nameof(Pre_Submarine_DrawPaintedColors)) { priority = Priority.Last });
                    count += 5;

                    if (mForceRem != null)
                    {
                        harmony.Patch(mForceRem, postfix: new HarmonyMethod(typeof(ClientDrawMapAndHudCacheOpt), nameof(Post_Submarine_ForceRemoveFromVisibleEntities)));
                        count++;
                    }
                    if (mSetForceOver != null)
                    {
                        harmony.Patch(mSetForceOver, postfix: new HarmonyMethod(typeof(ClientDrawMapAndHudCacheOpt), nameof(Post_Item_set_ForceDrawOverWater)));
                        count++;
                    }
                }
            }

            {
                MethodInfo? mGsDraw = typeof(GameScreen).GetMethod(nameof(GameScreen.Draw), AF, null, new[] { typeof(double), typeof(GraphicsDevice), typeof(SpriteBatch) }, null);
                if (mGsDraw != null)
                {
                    gameScreenDrawTranspilerApplied = false;
                    harmony.Patch(
                        mGsDraw,
                        prefix: new HarmonyMethod(typeof(ClientDrawMapAndHudCacheOpt), nameof(Pre_GameScreen_Draw)),
                        transpiler: new HarmonyMethod(typeof(ClientDrawMapAndHudCacheOpt), nameof(Transpile_GameScreen_Draw)),
                        finalizer: new HarmonyMethod(typeof(ClientDrawMapAndHudCacheOpt), nameof(Post_GameScreen_Draw)));
                    count++;
                }

                MethodInfo? mGsDrawMap = typeof(GameScreen).GetMethod(nameof(GameScreen.DrawMap), AF, null, new[] { typeof(GraphicsDevice), typeof(SpriteBatch), typeof(double) }, null);
                if (mGsDrawMap != null)
                {
                    trackedDrawMapMethod = mGsDrawMap;
                    gameScreenDrawMapTranspilerApplied = false;
                    DrawMapNullRtTranspilerApplied = false;
                    WaterCopySplitSkipApplied = false;
                    if (PatchSafety.HasOnlyKnownPatches(mGsDrawMap, PatchAllow.LuaCs | PatchAllow.BaroTurboTranspilers))
                    {
                        harmony.Patch(mGsDrawMap, transpiler: new HarmonyMethod(typeof(ClientDrawMapAndHudCacheOpt), nameof(Transpile_GameScreen_DrawMap)));
                        if (gameScreenDrawMapTranspilerApplied || DrawMapNullRtTranspilerApplied) { count++; }
                    }
                }
            }

            {
                MethodInfo? mDebugVerts = typeof(LightManager).GetMethod(nameof(LightManager.DebugDrawVertices), AF, null, new[] { typeof(SpriteBatch) }, null);
                if (mDebugVerts != null)
                {
                    trackedDebugDrawVertices = mDebugVerts;
                    harmony.Patch(mDebugVerts, prefix: new HarmonyMethod(typeof(ClientDrawMapAndHudCacheOpt), nameof(Pre_LightManager_DebugDrawVertices)) { priority = Priority.Last });
                    count++;
                }

                MethodInfo? mHighlights = typeof(LightManager).GetMethod("UpdateHighlights", AF, null, new[] { typeof(GraphicsDevice), typeof(SpriteBatch), typeof(Matrix), typeof(Camera) }, null);
                if (mHighlights != null)
                {
                    trackedUpdateHighlights = mHighlights;
                    harmony.Patch(mHighlights, prefix: new HarmonyMethod(typeof(ClientDrawMapAndHudCacheOpt), nameof(Pre_LightManager_UpdateHighlights)) { priority = Priority.Last });
                    count++;
                }

                MethodInfo? mRenderLm = typeof(LightManager).GetMethod(nameof(LightManager.RenderLightMap), AF, null, new[] { typeof(GraphicsDevice), typeof(SpriteBatch), typeof(Camera), typeof(RenderTarget2D) }, null);
                if (mRenderLm != null)
                {
                    trackedRenderLightMap = mRenderLm;
                    lightManagerRenderTranspilerApplied = false;
                    harmony.Patch(
                        mRenderLm,
                        prefix: new HarmonyMethod(typeof(ClientDrawMapAndHudCacheOpt), nameof(Pre_LightManager_RenderLightMap)) { priority = Priority.First },
                        transpiler: new HarmonyMethod(typeof(ClientDrawMapAndHudCacheOpt), nameof(Transpile_LightManager_RenderLightMap)));
                    harmony.Patch(
                        mRenderLm,
                        prefix: new HarmonyMethod(typeof(ClientDrawMapAndHudCacheOpt), nameof(Pre_LightManager_RenderLightMap_Fast)) { priority = Priority.Last });
                    if (lightManagerRenderTranspilerApplied) { count++; }
                }

                MethodInfo? mLos = typeof(LightManager).GetMethod(nameof(LightManager.UpdateObstructVision), AF, null, new[] { typeof(GraphicsDevice), typeof(SpriteBatch), typeof(Camera), typeof(Vector2) }, null);
                if (mLos != null)
                {
                    trackedLosMethod = mLos;
                    lightManagerLosTranspilerApplied = false;
                    LosNullRtTranspilerApplied = false;
                    harmony.Patch(mLos, transpiler: new HarmonyMethod(typeof(ClientDrawMapAndHudCacheOpt), nameof(Transpile_LightManager_UpdateObstructVision)));
                    if (lightManagerLosTranspilerApplied || LosNullRtTranspilerApplied) { count++; }
                }

                Type? convexHullType = typeof(GameMain).Assembly.GetType("Barotrauma.Lights.ConvexHull");
                if (convexHullType != null)
                {
                    MethodInfo? mGetHulls = convexHullType.GetMethod("GetHullsInRange", AF, null, new[] { typeof(Vector2), typeof(float), typeof(Submarine) }, null);
                    if (mGetHulls != null && createConvexHullList != null && clearConvexHullList != null && getHullListsCount != null && getHullListSubmarine != null && appendMatchingConvexHulls != null)
                    {
                        trackedGetHullsInRange = mGetHulls;
                        harmony.Patch(mGetHulls, prefix: new HarmonyMethod(typeof(ClientDrawMapAndHudCacheOpt), nameof(Pre_ConvexHull_GetHullsInRange)) { priority = Priority.Last });
                        count++;
                    }

                    MethodInfo? mCheckHulls = typeof(LightSource).GetMethod("CheckConvexHullsInRange", AF, null, Type.EmptyTypes, null);
                    if (mCheckHulls != null && lightHasOtherSubHulls != null)
                    {
                        trackedCheckConvexHulls = mCheckHulls;
                        harmony.Patch(
                            mCheckHulls,
                            prefix: new HarmonyMethod(typeof(ClientDrawMapAndHudCacheOpt), nameof(Pre_LightSource_CheckConvexHullsInRange)) { priority = Priority.Last },
                            postfix: new HarmonyMethod(typeof(ClientDrawMapAndHudCacheOpt), nameof(Post_LightSource_CheckConvexHullsInRange)));
                        count++;

                        var bumpPost = new HarmonyMethod(typeof(ClientDrawMapAndHudCacheOpt), nameof(Post_ConvexHull_BumpVersion));
                        ConstructorInfo? chCtor = convexHullType.GetConstructor(AF, null, new[] { typeof(Rectangle), typeof(bool), typeof(MapEntity) }, null);
                        MethodInfo? chSetEnabled = convexHullType.GetProperty("Enabled", AF)?.GetSetMethod(true);
                        MethodInfo? chMove = convexHullType.GetMethod("Move", AF, null, new[] { typeof(Vector2) }, null);
                        MethodInfo? chSetVerts = convexHullType.GetMethod("SetVertices", AF, null, new[] { typeof(Vector2[]), typeof(Vector2[]), typeof(bool), typeof(Matrix?) }, null);
                        MethodInfo? chRemove = convexHullType.GetMethod("Remove", AF, null, Type.EmptyTypes, null);

                        if (chCtor != null) { harmony.Patch(chCtor, postfix: bumpPost); count++; }
                        if (chSetEnabled != null) { harmony.Patch(chSetEnabled, postfix: bumpPost); count++; }
                        if (chMove != null) { harmony.Patch(chMove, postfix: bumpPost); count++; }
                        if (chSetVerts != null) { harmony.Patch(chSetVerts, postfix: bumpPost); count++; }
                        if (chRemove != null) { harmony.Patch(chRemove, postfix: bumpPost); count++; }
                    }
                }
            }

            {
                MethodInfo? mSpeech = typeof(SpeechBubbleManager).GetMethod(nameof(SpeechBubbleManager.DrawSpeechBubbles), AF, null, new[] { typeof(SpriteBatch), typeof(Camera) }, null);
                if (mSpeech != null)
                {
                    trackedDrawSpeechBubbles = mSpeech;
                    harmony.Patch(mSpeech, prefix: new HarmonyMethod(typeof(ClientDrawMapAndHudCacheOpt), nameof(Pre_SpeechBubbleManager_DrawSpeechBubbles)) { priority = Priority.Last });
                    count++;
                }

                MethodInfo? mWaterParts = typeof(LevelGenerationParams).GetMethod(nameof(LevelGenerationParams.DrawWaterParticles), AF, null, new[] { typeof(SpriteBatch), typeof(Camera), typeof(Vector2) }, null);
                if (mWaterParts != null)
                {
                    trackedDrawWaterParticles = mWaterParts;
                    harmony.Patch(mWaterParts, prefix: new HarmonyMethod(typeof(ClientDrawMapAndHudCacheOpt), nameof(Pre_LevelGenerationParams_DrawWaterParticles)) { priority = Priority.Last });
                    count++;
                }

                MethodInfo? mPmUpdateTransforms = typeof(ParticleManager).GetMethod(nameof(ParticleManager.UpdateTransforms), AF, null, Type.EmptyTypes, null);
                MethodInfo? mPmDraw = typeof(ParticleManager).GetMethod(
                    nameof(ParticleManager.Draw),
                    AF,
                    null,
                    new[] { typeof(SpriteBatch), typeof(bool), typeof(bool?), typeof(ParticleBlendState), typeof(bool?) },
                    null);
                MethodInfo? mPmCreate = typeof(ParticleManager).GetMethod(
                    nameof(ParticleManager.CreateParticle),
                    AF,
                    null,
                    new[]
                    {
                        typeof(ParticlePrefab), typeof(Vector2), typeof(Vector2), typeof(float),
                        typeof(Hull), typeof(ParticleDrawOrder), typeof(float), typeof(float), typeof(Tuple<Vector2, Vector2>)
                    },
                    null);
                if (mPmUpdateTransforms != null && mPmDraw != null)
                {
                    trackedParticleDraw = mPmDraw;
                    harmony.Patch(mPmUpdateTransforms, postfix: new HarmonyMethod(typeof(ClientDrawMapAndHudCacheOpt), nameof(Post_ParticleManager_UpdateTransforms)));
                    harmony.Patch(mPmDraw, prefix: new HarmonyMethod(typeof(ClientDrawMapAndHudCacheOpt), nameof(Pre_ParticleManager_Draw)) { priority = Priority.Last });
                    count += 2;
                    if (mPmCreate != null)
                    {
                        harmony.Patch(mPmCreate, postfix: new HarmonyMethod(typeof(ClientDrawMapAndHudCacheOpt), nameof(Post_ParticleManager_CreateParticle)));
                        count++;
                    }
                }

                MethodInfo? mHullUpdateStatic = typeof(Hull).GetMethod(nameof(Hull.UpdateVertices), AF, null, new[] { typeof(Camera), typeof(WaterRenderer) }, null);
                MethodInfo? mHullUpdateInst = typeof(Hull).GetMethod("UpdateVertices", AF, null, new[] { typeof(Camera), typeof(EntityGrid), typeof(WaterRenderer) }, null);
                if (mHullUpdateStatic != null && mHullUpdateInst != null)
                {
                    hullUpdateVerticesTranspilerApplied = false;
                    harmony.Patch(mHullUpdateInst, transpiler: new HarmonyMethod(typeof(ClientDrawMapAndHudCacheOpt), nameof(Transpile_Hull_UpdateVertices)));
                    if (hullUpdateVerticesTranspilerApplied)
                    {
                        harmony.Patch(
                            mHullUpdateStatic,
                            prefix: new HarmonyMethod(typeof(ClientDrawMapAndHudCacheOpt), nameof(Pre_Hull_UpdateVertices)),
                            finalizer: new HarmonyMethod(typeof(ClientDrawMapAndHudCacheOpt), nameof(Final_Hull_UpdateVertices)));
                        count += 2;
                    }
                }

                MethodInfo? mDrawLightVol = typeof(LightSource).GetMethod(
                    nameof(LightSource.DrawLightVolume),
                    AF,
                    null,
                    new[] { typeof(SpriteBatch), typeof(BasicEffect), typeof(Matrix), typeof(bool), typeof(int).MakeByRefType() },
                    null);
                if (mDrawLightVol != null)
                {
                    trackedDrawLightVolume = mDrawLightVol;
                    lightVolumeTranspilerApplied = false;
                    harmony.Patch(mDrawLightVol, transpiler: new HarmonyMethod(typeof(ClientDrawMapAndHudCacheOpt), nameof(Transpile_LightSource_DrawLightVolume)));
                    if (lightVolumeTranspilerApplied) { count++; }
                }

                MethodInfo? mDrawLightSprite = typeof(LightSource).GetMethod(
                    nameof(LightSource.DrawSprite),
                    AF,
                    null,
                    new[] { typeof(SpriteBatch), typeof(Camera) },
                    null);
                if (mDrawLightSprite != null)
                {
                    LightSpriteDrawTranspilerApplied = false;
                    harmony.Patch(mDrawLightSprite, transpiler: new HarmonyMethod(typeof(ClientDrawMapAndHudCacheOpt), nameof(Transpile_LightSource_DrawSprite)));
                    if (LightSpriteDrawTranspilerApplied) { count++; }
                }

                trackedStructureDraw = typeof(Structure).GetMethod(
                    nameof(Structure.Draw),
                    AF,
                    null,
                    new[] { typeof(SpriteBatch), typeof(bool), typeof(bool), typeof(Effect) },
                    null);
                trackedStructureDrawDamage = typeof(Structure).GetMethod(
                    nameof(Structure.DrawDamage),
                    AF,
                    null,
                    new[] { typeof(SpriteBatch), typeof(Effect), typeof(bool) },
                    null);

                MethodInfo? mRenderWalls = typeof(LevelRenderer).GetMethod(
                    nameof(LevelRenderer.RenderWalls),
                    AF,
                    null,
                    new[] { typeof(GraphicsDevice), typeof(Camera) },
                    null);
                if (mRenderWalls != null)
                {
                    trackedRenderWalls = mRenderWalls;
                    harmony.Patch(mRenderWalls, prefix: new HarmonyMethod(typeof(ClientDrawMapAndHudCacheOpt), nameof(Pre_LevelRenderer_RenderWalls)) { priority = Priority.Last });
                    count++;
                }

                MethodInfo? mLomDrawObjects = typeof(LevelObjectManager).GetMethod(
                    "DrawObjects",
                    AF,
                    null,
                    new[] { typeof(SpriteBatch), typeof(Camera), typeof(BackgroundCreatureManager), typeof(List<ILevelRenderableObject>) },
                    null);
                if (mLomDrawObjects != null)
                {
                    trackedLomDrawObjects = mLomDrawObjects;
                    harmony.Patch(mLomDrawObjects, prefix: new HarmonyMethod(typeof(ClientDrawMapAndHudCacheOpt), nameof(Pre_LevelObjectManager_DrawObjects)) { priority = Priority.Last });
                    count++;
                }

                MethodInfo? mDefDraw = typeof(DeformableSprite).GetMethod(
                    nameof(DeformableSprite.Draw),
                    AF,
                    null,
                    new[] { typeof(Camera), typeof(Vector3), typeof(Vector2), typeof(float), typeof(Vector2), typeof(Color), typeof(bool), typeof(bool) },
                    null);
                if (mDefDraw != null)
                {
                    trackedDeformDraw = mDefDraw;
                    harmony.Patch(mDefDraw, prefix: new HarmonyMethod(typeof(ClientDrawMapAndHudCacheOpt), nameof(Pre_DeformableSprite_Draw)) { priority = Priority.Last });
                    count++;
                }

                MethodInfo? mDefReset = typeof(DeformableSprite).GetMethod(nameof(DeformableSprite.Reset), AF, null, Type.EmptyTypes, null);
                if (mDefReset != null)
                {
                    trackedDeformReset = mDefReset;
                    harmony.Patch(mDefReset, prefix: new HarmonyMethod(typeof(ClientDrawMapAndHudCacheOpt), nameof(Pre_DeformableSprite_Reset)) { priority = Priority.Last });
                    count++;
                }

                MethodInfo? mGetDrawDepth = typeof(MapEntity).GetMethod(
                    nameof(MapEntity.GetDrawDepth),
                    AF,
                    null,
                    new[] { typeof(float), typeof(Sprite) },
                    null);
                if (mGetDrawDepth != null)
                {
                    trackedGetDrawDepth = mGetDrawDepth;
                    harmony.Patch(mGetDrawDepth, prefix: new HarmonyMethod(typeof(ClientDrawMapAndHudCacheOpt), nameof(Pre_MapEntity_GetDrawDepth)) { priority = Priority.Last });
                    count++;
                }

                MethodInfo? mSetColorStr = typeof(BackgroundSection).GetMethod(nameof(BackgroundSection.SetColorStrength), AF, null, new[] { typeof(float) }, null);
                if (mSetColorStr != null)
                {
                    harmony.Patch(mSetColorStr, postfix: new HarmonyMethod(typeof(ClientDrawMapAndHudCacheOpt), nameof(Post_BackgroundSection_SetColorStrength)));
                    count++;
                }

                MethodInfo? mCreateBgSecs = typeof(Hull).GetMethod("CreateBackgroundSections", AF, null, Type.EmptyTypes, null);
                if (mCreateBgSecs != null)
                {
                    harmony.Patch(mCreateBgSecs, postfix: new HarmonyMethod(typeof(ClientDrawMapAndHudCacheOpt), nameof(Post_Hull_CreateBackgroundSections)));
                    count++;
                }
            }

            {
                MethodInfo? mGuiDraw = typeof(GUI).GetMethod(nameof(GUI.Draw), AF, null, new[] { typeof(Camera), typeof(SpriteBatch) }, null);
                if (mGuiDraw != null && guiDrawCursor != null && guiMessages != null && isWorldMessage != null && guiGetSavingIndicatorAlpha != null && guiClearUsedIndicatorAngles != null && playerInputGetMouseState != null && playerInputGetOldMouseState != null)
                {
                    trackedGuiDraw = mGuiDraw;
                    callOriginalGuiDraw = TryCreateOriginalGuiDrawDelegate(mGuiDraw);
                    harmony.Patch(mGuiDraw, prefix: new HarmonyMethod(typeof(ClientDrawMapAndHudCacheOpt), nameof(Pre_GUI_Draw)) { priority = Priority.Last });
                    count++;
                }
            }
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.LogWarning($"ClientDrawMapAndHudCacheOpt bind failed: {ex.Message}");
        }

        RefreshExternalPatchSafety();
        if (TryBindNoHaloRenderLightMap()) { count++; }
        if (TryBindDhdDrawShortCircuit()) { count += 2; }
        patchedCount = count;
        patched = count > 0;
    }

    private static void ClearRoundCaches()
    {
        bucketBackAll.Clear();
        bucketBackStructNormal.Clear();
        bucketBackStructBehindSubs.Clear();
        bucketBackNonDeep.Clear();
        bucketFrontAll.Clear();
        bucketDamageableSorted.Clear();
        bucketPaintedHulls.Clear();
        damageableTempStructs.Clear();
        bucketSourceList = null;
        bucketSourceCount = -1;
        bucketSourceCullTime = -1.0;
        bucketsValid = false;

        drawCharsNormalFirst.Clear();
        drawCharsDeformedFirst.Clear();
        drawCharsDeformedLast.Clear();
        drawCharsNormalLast.Clear();
        charCullMetrics?.Clear();

        lightObstructChars.Clear();
        lightObstructHasDeform.Clear();
        lastFrameHadLimbLights = false;

        if (losHullsBufObj != null && clearConvexHullList != null)
        {
            try { clearConvexHullList(losHullsBufObj); } catch { }
        }

        lightHullCaches?.Clear();
        wallBufferBoundsCache?.Clear();
        staticWallAabbCache?.Clear();
        lastLightSortHullVersion = -1;
        lastLightSortSubsVersion = -1;
        hullPaintCaches?.Clear();
        paintedSectionsVersion++;
        ResetDeformSpriteCaches();
        visibleHullsFlat.Clear();
        excessShadowLights.Clear();
        inContiguousLightVolumeLoop = false;
        lightEffectAppliedInLoop = false;
        charVisUpdatedThisFrame = false;
        OnLightBatchRoundBoundary();
        Array.Clear(cachedSubs);
        lastLoadedSubsCount = -1;
        loadedSubsPosVersion++;
        convexHullMutationVersion++;

        hudCacheExplicitDirty = true;
        hudPreparedForFrame = false;
        hudPreparedWidth = 0;
        hudPreparedHeight = 0;
        hudDecisionHandledInGameScreen = false;
        DisposeHudCacheRt();

        particleBucketMask = 0;
        particleVisibleBucketMask = 0;
        hasWaterVisibleParticle = false;
        lastScannedHasCamera = false;
        lastScannedWorldView = Rectangle.Empty;
        particleBucketMaskValid = false;
        lastScannedParticleManager = null;
        lastScannedParticleCount = -1;
        skipWaterCopyThisFrame = false;
        cachedHullWaterTransformValid = false;
        noHaloProbedThisRound = false;
        dhdProbedThisRound = false;
    }

    public void OnRoundBoundary()
    {
        ClearRoundCaches();
        RefreshExternalPatchSafety();
        if (patched)
        {
            TryBindNoHaloRenderLightMap();
            TryBindDhdDrawShortCircuit();
        }
    }

    public void OnUnpatched()
    {
        patched = false;
        patchedCount = 0;

        ClearRoundCaches();
        OnLightBatchUnpatched();
        excessShadowLights.TrimExcess();
        damageableSortKeys = Array.Empty<DamageableSortKey>();
        losShadowVertBuf = Array.Empty<VertexPositionColor>();
        losPenumbraVertBuf = Array.Empty<VertexPositionTexture>();
        losHullsBufObj = null;

        cachedSubs = Array.Empty<Submarine?>();
        cachedSubPositions = Array.Empty<Vector2>();
        cachedSubHiddenPositions = Array.Empty<Vector2>();
        cachedSubBorders = Array.Empty<Rectangle>();
        cachedSubHasNearbyOther = Array.Empty<bool>();

        charCullMetrics = null;
        lightHullCaches = null;
        wallBufferBoundsCache = null;
        staticWallAabbCache = null;
        hullPaintCaches = null;
        ResetDeformSpriteCaches();

        createConvexHullList = null;
        clearConvexHullList = null;
        getHullListsCount = null;
        getHullListSubmarine = null;
        appendMatchingConvexHulls = null;
        lightHasOtherSubHulls = null;
        guiMessages = null;
        isWorldMessage = null;
        guiGetSavingIndicatorAlpha = null;
        guiClearUsedIndicatorAngles = null;
        guiDrawCursor = null;
        playerInputGetMouseState = null;
        playerInputGetOldMouseState = null;
        sprayerType = null;
        sonarType = null;
        electricalDischargerType = null;
        drawAllElectricalDischargers = null;
        getShadowListItems = null;
        getPenumbraListItems = null;

        activeHarmony = null;
        patchedNoHaloRenderLightMap = null;
        noHaloFastActive = false;
        noHaloHasPostfixes = false;
        noHaloProbedThisRound = false;
        ClearDhdDrawShortCircuit();
        dhdProbedThisRound = false;

        BlendState? bs = hudCompositeBlendState;
        hudCompositeBlendState = null;
        if (bs != null)
        {
            try { bs.Dispose(); } catch { }
        }

        trackedCullEntities = null;
        trackedDrawBack = null;
        trackedDrawFront = null;
        trackedDrawDamageable = null;
        trackedDrawPaintedColors = null;
        trackedDebugDrawVertices = null;
        trackedUpdateHighlights = null;
        trackedGetHullsInRange = null;
        trackedCheckConvexHulls = null;
        trackedDrawSpeechBubbles = null;
        trackedDrawWaterParticles = null;
        trackedGuiDraw = null;
        trackedRenderLightMap = null;
        trackedParticleDraw = null;
        trackedStructureDraw = null;
        trackedStructureDrawDamage = null;
        trackedRenderWalls = null;
        trackedLosMethod = null;
        trackedDrawMapMethod = null;
        trackedLomDrawObjects = null;
        trackedDeformDraw = null;
        trackedDeformReset = null;
        trackedGetDrawDepth = null;
        trackedDrawLightVolume = null;

        canFastSubmarineDraw = false;
        canFastDebugDrawVertices = false;
        canFastUpdateHighlights = false;
        canFastGetHullsInRange = false;
        canFastCheckConvexHulls = false;
        canFastSpeechBubbles = false;
        canFastWaterParticles = false;
        canFastGuiDraw = false;
        canFastParticleDraw = false;
        canFastDrawMap = false;
        canSkipWaterCopyParticleDraw = false;
        canFastRenderWalls = false;
        canFastRenderLightMap = false;
        renderLightMapHasPostfixes = false;
        canSkipDeadNullRt = false;
        canFastLomDrawObjects = false;
        canFastDeformDraw = false;
        canFastDeformReset = false;
        canFastGetDrawDepth = false;
        canBatchShadowLights = false;
        canSkipStructureDrawDamage = false;

        gameScreenDrawTranspilerApplied = false;
        gameScreenDrawMapTranspilerApplied = false;
        lightManagerRenderTranspilerApplied = false;
        lightManagerLosTranspilerApplied = false;
        LosNullRtTranspilerApplied = false;
        DrawMapNullRtTranspilerApplied = false;
        WaterCopySplitSkipApplied = false;
        hullUpdateVerticesTranspilerApplied = false;
        lightVolumeTranspilerApplied = false;
        LightSpriteDrawTranspilerApplied = false;

        incompatibleHudModDetected = false;
        incompatibleHudModName = null;
        guiDrawExternalBlocker = null;
        callOriginalGuiDraw = null;
        isRenderingHudCache = false;
        Array.Clear(hudBypassReasons, 0, hudBypassReasons.Length);
    }

    public void ResetCounters()
    {
        SubBucketRebuilds = 0;
        SubBucketDrawHits = 0;
        CoarseCulledCharacters = 0;
        SkippedEmptyLimbLightPasses = 0;
        SkippedEmptyDeformLightPasses = 0;
        SkippedHighlightPasses = 0;
        SkippedDebugDrawVertices = 0;
        CachedLightHullChecks = 0;
        ZeroAllocLosPasses = 0;
        SkippedGrainPasses = 0;
        SkippedEmptySpeechBubbles = 0;
        FastWaterParticleDraws = 0;
        SkippedEmptyParticleDraws = 0;
        SkippedWaterRtCopies = 0;
        SkippedDhdStructureDraws = 0;
        NoHaloFastLightFrames = 0;
        CulledWallBuffers = 0;
        CulledWallChunks = 0;
        SkippedLightPrioritySorts = 0;
        SkippedLightEffectApplies = 0;
        SkippedDeadNullRenderTargets = 0;
        CulledLevelObjects = 0;
        FastDeformDraws = 0;
        SkippedDeformArrayUploads = 0;
        SkippedCleanPaintedHulls = 0;
        SkippedDeepDamageableStructures = 0;
        ResetLightBatchCounters();
        HudCacheHits = 0;
        HudCacheMisses = 0;
        HudCacheBypasses = 0;
        HudCacheRefreshTicks = 0;
        HudCacheRefreshCalls = 0;
        Array.Clear(hudBypassReasons, 0, hudBypassReasons.Length);
    }

    internal static string GetHudCacheBrief()
    {
        string hudState;
        if (!patched || !hudCacheEnabled)
        {
            hudState = "OFF";
        }
        else if (incompatibleHudModDetected)
        {
            hudState = $"BYPASS(incompat:{incompatibleHudModName})";
        }
        else if (!canFastGuiDraw)
        {
            hudState = $"BYPASS(extPatch:{guiDrawExternalBlocker ?? "unknown"})";
        }
        else
        {
            hudState = "ON";
        }

        string bypText;
        if (HudCacheBypasses > 0)
        {
            HudBypassReason topReason = HudBypassReason.None;
            long topCount = 0;
            for (int i = 1; i < (int)HudBypassReason.Count; i++)
            {
                long c = hudBypassReasons[i];
                if (c > topCount)
                {
                    topCount = c;
                    topReason = (HudBypassReason)i;
                }
            }
            bypText = topReason != HudBypassReason.None
                ? $"{HudCacheBypasses:N0}({topReason})"
                : $"{HudCacheBypasses:N0}";
        }
        else
        {
            bypText = "0";
        }

        return $"HudCache={hudState} [hit={HudCacheHits:N0}/miss={HudCacheMisses:N0}/byp={bypText}]";
    }

    public string GetSummary()
    {
        return $"{GetHudCacheBrief()}, subBuckets={SubBucketDrawHits:N0}(re={SubBucketRebuilds:N0}), cullChar={CoarseCulledCharacters:N0}, cullWalls={CulledWallBuffers:N0}b/{CulledWallChunks:N0}c, cullLvlObj={CulledLevelObjects:N0}, deform={FastDeformDraws:N0}(skipArr={SkippedDeformArrayUploads:N0}), skipPaint={SkippedCleanPaintedHulls:N0}, skipDeepDmg={SkippedDeepDamageableStructures:N0}, skipLimbLt={SkippedEmptyLimbLightPasses:N0}, skipDefLt={SkippedEmptyDeformLightPasses:N0}, skipHl={SkippedHighlightPasses:N0}, lightHullHit={CachedLightHullChecks:N0}, skipLtSort={SkippedLightPrioritySorts:N0}, skipLtFx={SkippedLightEffectApplies:N0}, batchLt={BatchedShadowLights:N0}/{ShadowLightBatchDraws:N0}, skipNullRt={SkippedDeadNullRenderTargets:N0}, losZeroAlloc={ZeroAllocLosPasses:N0}, skipGrain={SkippedGrainPasses:N0}, skipBubble={SkippedEmptySpeechBubbles:N0}, waterFast={FastWaterParticleDraws:N0}, skipPart={SkippedEmptyParticleDraws:N0}, skipWaterRt={SkippedWaterRtCopies:N0}, skipDhd={SkippedDhdStructureDraws:N0}, cgdFast={NoHaloFastLightFrames:N0}";
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsFromOutpostDrawnBehindSubs(Entity e)
    {
        return e.Submarine is { Info.OutpostGenerationParams.DrawBehindSubs: true };
    }

    internal static void SortDamageableKeys(Span<DamageableSortKey> keys)
    {
        keys.Sort(DamageableSortKeyComparer.Instance);
    }

    private static void RebuildSubmarineBuckets(List<MapEntity> visible)
    {
        bucketBackAll.Clear();
        bucketBackStructNormal.Clear();
        bucketBackStructBehindSubs.Clear();
        bucketBackNonDeep.Clear();
        bucketFrontAll.Clear();
        bucketDamageableSorted.Clear();
        bucketPaintedHulls.Clear();
        damageableTempStructs.Clear();

        int count = visible.Count;
        int dmgCount = 0;

        for (int i = 0; i < count; i++)
        {
            MapEntity e = visible[i];
            if (e == null || e.Removed) { continue; }

            if (e is Structure s)
            {
                if (s.DrawBelowWater)
                {
                    bucketBackAll.Add(s);
                    bool deepOrBg = s.SpriteDepth >= 0.9f || s.Prefab.BackgroundSprite != null;
                    if (deepOrBg)
                    {
                        if (IsFromOutpostDrawnBehindSubs(s))
                        {
                            bucketBackStructBehindSubs.Add(s);
                        }
                        else
                        {
                            bucketBackStructNormal.Add(s);
                        }
                    }
                    if (s.SpriteDepth < 0.9f)
                    {
                        bucketBackNonDeep.Add(s);
                    }
                }

                if (s.DrawDamageEffect)
                {
                    if (dmgCount >= damageableSortKeys.Length)
                    {
                        int newCap = Math.Max(64, damageableSortKeys.Length == 0 ? 128 : damageableSortKeys.Length * 2);
                        Array.Resize(ref damageableSortKeys, newCap);
                    }
                    int payloadIdx = damageableTempStructs.Count;
                    damageableTempStructs.Add(s);
                    damageableSortKeys[dmgCount++] = new DamageableSortKey(s.GetDrawDepth(), i, payloadIdx);
                }
                else if (s.DrawOverWater)
                {
                    bucketFrontAll.Add(s);
                }
            }
            else if (e is Item item)
            {
                // Include any item with a Sprite in back candidates (DrawBelowWater re-checked at draw time
                // so picking up / dropping / placing an item updates immediately within the 0.25s cull window).
                if (item.Sprite != null)
                {
                    bucketBackAll.Add(item);
                    bucketBackNonDeep.Add(item);
                }
                if (item.DrawOverWater || item.Sprite == null || item.SpriteDepth <= 0.5f)
                {
                    bucketFrontAll.Add(item);
                }
            }
            else if (e is Hull hull)
            {
                bucketBackAll.Add(hull);
                bucketBackNonDeep.Add(hull);
                if (hull.SupportsPaintedColors)
                {
                    bucketPaintedHulls.Add(hull);
                }
            }
            else
            {
                if (e.DrawBelowWater)
                {
                    bucketBackAll.Add(e);
                    bucketBackNonDeep.Add(e);
                }
                if (e.DrawOverWater)
                {
                    bucketFrontAll.Add(e);
                }
            }
        }

        if (dmgCount > 0)
        {
            if (dmgCount > 1)
            {
                SortDamageableKeys(damageableSortKeys.AsSpan(0, dmgCount));
            }
            for (int i = 0; i < dmgCount; i++)
            {
                bucketDamageableSorted.Add(damageableTempStructs[damageableSortKeys[i].PayloadIndex]);
            }
            damageableTempStructs.Clear();
        }

        bucketSourceList = visible;
        bucketSourceCount = count;
        bucketSourceCullTime = SubPrevCullTime(null);
        bucketsValid = true;
        SubBucketRebuilds++;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool EnsureSubmarineBucketsFresh(List<MapEntity> visible)
    {
        double cullTime = SubPrevCullTime(null);
        if (!bucketsValid || !ReferenceEquals(bucketSourceList, visible) || bucketSourceCount != visible.Count || bucketSourceCullTime != cullTime)
        {
            RebuildSubmarineBuckets(visible);
        }
        return true;
    }

    private static void Pre_Submarine_CullEntities(out double __state)
    {
        __state = SubPrevCullTime(null);
    }

    private static void Post_Submarine_CullEntities(double __state)
    {
        if (!canFastSubmarineDraw) { return; }
        List<MapEntity>? visible = SubVisibleEntities(null);
        if (visible == null)
        {
            bucketsValid = false;
            return;
        }
        double afterTime = SubPrevCullTime(null);
        if (afterTime != __state || !bucketsValid || !ReferenceEquals(bucketSourceList, visible) || bucketSourceCount != visible.Count)
        {
            RebuildSubmarineBuckets(visible);
        }
    }

    private static void Post_Submarine_ForceRemoveFromVisibleEntities()
    {
        bucketsValid = false;
    }

    private static void Post_Item_set_ForceDrawOverWater(bool value)
    {
        if (value)
        {
            bucketsValid = false;
        }
    }

    internal static void DrawBackNormalStructures(SpriteBatch spriteBatch, bool editing, Predicate<MapEntity>? predicate)
    {
        List<MapEntity>? visible = SubVisibleEntities(null);
        if (editing || !canFastDrawMap || !canFastSubmarineDraw || visible == null)
        {
            Submarine.DrawBack(spriteBatch, editing, predicate);
            return;
        }

        EnsureSubmarineBucketsFresh(visible);
        SubBucketDrawHits++;
        int count = bucketBackStructNormal.Count;
        for (int i = 0; i < count; i++)
        {
            Structure s = bucketBackStructNormal[i];
            if (!s.Removed)
            {
                s.Draw(spriteBatch, false, true);
            }
        }
    }

    internal static void DrawBackBehindSubsStructures(SpriteBatch spriteBatch, bool editing, Predicate<MapEntity>? predicate)
    {
        List<MapEntity>? visible = SubVisibleEntities(null);
        if (editing || !canFastDrawMap || !canFastSubmarineDraw || visible == null)
        {
            Submarine.DrawBack(spriteBatch, editing, predicate);
            return;
        }

        EnsureSubmarineBucketsFresh(visible);
        SubBucketDrawHits++;
        int count = bucketBackStructBehindSubs.Count;
        for (int i = 0; i < count; i++)
        {
            Structure s = bucketBackStructBehindSubs[i];
            if (!s.Removed)
            {
                s.Draw(spriteBatch, false, true);
            }
        }
    }

    internal static void DrawBackNonDeepEntities(SpriteBatch spriteBatch, bool editing, Predicate<MapEntity>? predicate)
    {
        List<MapEntity>? visible = SubVisibleEntities(null);
        if (editing || !canFastDrawMap || !canFastSubmarineDraw || visible == null)
        {
            Submarine.DrawBack(spriteBatch, editing, predicate);
            return;
        }

        EnsureSubmarineBucketsFresh(visible);
        SubBucketDrawHits++;
        int count = bucketBackNonDeep.Count;
        for (int i = 0; i < count; i++)
        {
            MapEntity e = bucketBackNonDeep[i];
            if (e.Removed) { continue; }
            if (e is Structure || e.DrawBelowWater)
            {
                e.Draw(spriteBatch, false, true);
            }
        }
    }

    private static bool Pre_Submarine_DrawBack(bool __runOriginal, SpriteBatch spriteBatch, bool editing, Predicate<MapEntity>? predicate)
    {
        if (!__runOriginal || editing || !canFastSubmarineDraw) { return true; }
        List<MapEntity>? visible = SubVisibleEntities(null);
        if (visible == null) { return true; }

        EnsureSubmarineBucketsFresh(visible);
        SubBucketDrawHits++;
        int count = bucketBackAll.Count;
        if (predicate == null)
        {
            for (int i = 0; i < count; i++)
            {
                MapEntity e = bucketBackAll[i];
                if (!e.Removed && (e is Structure || e.DrawBelowWater))
                {
                    e.Draw(spriteBatch, false, true);
                }
            }
        }
        else
        {
            for (int i = 0; i < count; i++)
            {
                MapEntity e = bucketBackAll[i];
                if (!e.Removed && (e is Structure || e.DrawBelowWater) && predicate(e))
                {
                    e.Draw(spriteBatch, false, true);
                }
            }
        }
        return false;
    }

    private static bool Pre_Submarine_DrawFront(bool __runOriginal, SpriteBatch spriteBatch, bool editing, Predicate<MapEntity>? predicate)
    {
        if (!__runOriginal || editing || GameMain.DebugDraw || !canFastSubmarineDraw) { return true; }
        List<MapEntity>? visible = SubVisibleEntities(null);
        if (visible == null) { return true; }

        EnsureSubmarineBucketsFresh(visible);
        SubBucketDrawHits++;
        int count = bucketFrontAll.Count;
        if (predicate == null)
        {
            for (int i = 0; i < count; i++)
            {
                MapEntity e = bucketFrontAll[i];
                if (!e.Removed && e.DrawOverWater)
                {
                    e.Draw(spriteBatch, false, false);
                }
            }
        }
        else
        {
            for (int i = 0; i < count; i++)
            {
                MapEntity e = bucketFrontAll[i];
                if (!e.Removed && e.DrawOverWater && predicate(e))
                {
                    e.Draw(spriteBatch, false, false);
                }
            }
        }
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool ShouldSkipStructureDrawDamage(Structure s)
    {
        if (s.IsHidden) { return true; }
        Sprite? sp = s.Prefab.Sprite;
        if (sp == null) { return true; }
        float realDepth = s.SpriteDepthOverrideIsSet ? s.SpriteOverrideDepth : sp.Depth;
        return realDepth > 0.5f;
    }

    private static bool Pre_Submarine_DrawDamageable(bool __runOriginal, SpriteBatch spriteBatch, Effect damageEffect, bool editing, Predicate<MapEntity>? predicate)
    {
        if (!__runOriginal || editing || GameMain.DebugDraw || !canFastSubmarineDraw) { return true; }
        List<MapEntity>? visible = SubVisibleEntities(null);
        if (visible == null) { return true; }

        EnsureSubmarineBucketsFresh(visible);
        SubBucketDrawHits++;
        bool allowSkip = canSkipStructureDrawDamage;
        int count = bucketDamageableSorted.Count;
        for (int i = 0; i < count; i++)
        {
            Structure s = bucketDamageableSorted[i];
            if (s.Removed || (predicate != null && !predicate(s))) { continue; }
            if (allowSkip && ShouldSkipStructureDrawDamage(s))
            {
                SkippedDeepDamageableStructures++;
                continue;
            }
            s.DrawDamage(spriteBatch, damageEffect, false);
        }
        return false;
    }

    private static void Post_BackgroundSection_SetColorStrength(float __result)
    {
        if (__result >= 0f)
        {
            paintedSectionsVersion++;
        }
    }

    private static void Post_Hull_CreateBackgroundSections()
    {
        paintedSectionsVersion++;
    }

    private static bool HullHasPaintedSections(Hull h)
    {
        List<BackgroundSection>? sections = h.BackgroundSections;
        if (sections == null || sections.Count == 0) { return false; }

        int ver = paintedSectionsVersion;
        int secCount = sections.Count;
        HullPaintCache? cache = hullPaintCaches?.GetOrCreateValue(h);
        if (cache != null && cache.Version == ver && ReferenceEquals(cache.SectionsRef, sections) && cache.SectionsCount == secCount)
        {
            return cache.HasPaintedSection;
        }

        bool hasPainted = false;
        for (int i = 0; i < secCount; i++)
        {
            if (sections[i].ColorStrength >= 0.01f)
            {
                hasPainted = true;
                break;
            }
        }

        if (cache != null)
        {
            cache.Version = ver;
            cache.SectionsRef = sections;
            cache.SectionsCount = secCount;
            cache.HasPaintedSection = hasPainted;
        }
        return hasPainted;
    }

    private static bool Pre_MapEntity_GetDrawDepth(bool __runOriginal, MapEntity __instance, float baseDepth, Sprite? sprite, ref float __result)
    {
        if (!__runOriginal || !canFastGetDrawDepth) { return true; }
        int sortKey = 0;
        if (sprite != null)
        {
            Texture2D? tex = SpriteTextureDirect(sprite) ?? sprite.Texture;
            if (tex != null)
            {
                sortKey = tex.SortingKey;
            }
        }
        float depth = baseDepth + ((uint)sortKey % 100u) * 0.000001f + (__instance.ID & 15) * 0.00000006f;
        __result = depth > 1.0f ? 1.0f : depth;
        return false;
    }

    private static bool Pre_Submarine_DrawPaintedColors(bool __runOriginal, SpriteBatch spriteBatch, bool editing, Predicate<MapEntity>? predicate, float depth)
    {
        if (!__runOriginal || editing || !canFastSubmarineDraw) { return true; }
        List<MapEntity>? visible = SubVisibleEntities(null);
        if (visible == null) { return true; }

        EnsureSubmarineBucketsFresh(visible);
        SubBucketDrawHits++;
        int count = bucketPaintedHulls.Count;
        for (int i = 0; i < count; i++)
        {
            Hull h = bucketPaintedHulls[i];
            if (h.Removed || !h.SupportsPaintedColors || (predicate != null && !predicate(h)))
            {
                continue;
            }
            if (!HullHasPaintedSections(h))
            {
                SkippedCleanPaintedHulls++;
                continue;
            }
            h.DrawSectionColors(spriteBatch, depth);
        }
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsPointOutsideFrustumYUp(Vector2 worldPos, Rectangle worldView, float radius)
    {
        // Barotrauma Camera.WorldView is Y-up:
        //   Left   = worldView.X
        //   Right  = worldView.X + worldView.Width
        //   Top    = worldView.Y
        //   Bottom = worldView.Y - worldView.Height
        return worldPos.X < worldView.X - radius
            || worldPos.X > worldView.X + worldView.Width + radius
            || worldPos.Y < worldView.Y - worldView.Height - radius
            || worldPos.Y > worldView.Y + radius;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsRectOutsideFrustumYUp(Rectangle worldRect, Rectangle worldView, float margin)
    {
        float rectLeft = worldRect.X;
        float rectRight = worldRect.X + worldRect.Width;
        float rectTop = worldRect.Y;
        float rectBottom = worldRect.Y - worldRect.Height;

        return rectRight < worldView.X - margin
            || rectLeft > worldView.X + worldView.Width + margin
            || rectTop < worldView.Y - worldView.Height - margin
            || rectBottom > worldView.Y + margin;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static float ComputeConservativeCharacterRadius(
        float sumLimbDiameters,
        float maxLimbDistPlusExtent,
        float maxLimbLightRange,
        float maxEquippedLightRange)
    {
        float reach = sumLimbDiameters > maxLimbDistPlusExtent ? sumLimbDiameters : maxLimbDistPlusExtent;
        float lightReach = maxLimbLightRange > maxEquippedLightRange ? maxLimbLightRange : maxEquippedLightRange;
        float maxExtent = reach > lightReach ? reach : lightReach;
        return maxExtent + CharacterCullSafetyMargin;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool ShouldSkipCharacterCoarse(
        bool enabled,
        bool isVisible,
        bool isControlled,
        bool isBoss,
        bool debugDraw,
        bool hasSeveredLimb,
        Vector2 worldPos,
        Rectangle worldView,
        float conservativeRadius)
    {
        if (!enabled || isVisible || isControlled || isBoss || debugDraw || hasSeveredLimb)
        {
            return false;
        }
        return IsPointOutsideFrustumYUp(worldPos, worldView, conservativeRadius);
    }

    private static float GetItemLightRange(Item? item)
    {
        if (item == null || item.Removed) { return 0f; }
        float maxRange = 0f;
        List<ItemComponent> comps = item.Components;
        for (int i = 0; i < comps.Count; i++)
        {
            if (comps[i] is LightComponent lc)
            {
                float r = lc.Light != null ? Math.Max(lc.Range, lc.Light.TextureRange) : lc.Range;
                if (r > maxRange) { maxRange = r; }
            }
        }
        return maxRange;
    }

    private static float GetMaxEquippedLightRange(Character c)
    {
        CharacterInventory? inv = c.Inventory;
        if (inv == null) { return 0f; }

        float maxRange = 0f;
        Item? right = inv.GetItemInLimbSlot(InvSlotType.RightHand);
        if (right != null) { maxRange = Math.Max(maxRange, GetItemLightRange(right)); }

        Item? left = inv.GetItemInLimbSlot(InvSlotType.LeftHand);
        if (left != null && left != right) { maxRange = Math.Max(maxRange, GetItemLightRange(left)); }

        Item? head = inv.GetItemInLimbSlot(InvSlotType.Head);
        if (head != null) { maxRange = Math.Max(maxRange, GetItemLightRange(head)); }

        Item? outer = inv.GetItemInLimbSlot(InvSlotType.OuterClothes);
        if (outer != null) { maxRange = Math.Max(maxRange, GetItemLightRange(outer)); }

        return maxRange;
    }

    internal static void UpdateCharactersVisibility(Camera cam)
    {
        visibilityFrameCounter++;
        List<Character> chars = Character.CharacterList;
        int charCount = chars.Count;
        Rectangle worldView = cam.WorldView;
        Character? controlled = Character.Controlled;
        bool debugDraw = GameMain.DebugDraw;
        ConditionalWeakTable<Character, CharCullMetrics>? table = charCullMetrics;

        for (int i = 0; i < charCount; i++)
        {
            Character c = chars[i];
            Ragdoll? anim = c.AnimController;
            if (anim == null) { continue; }
            Limb[] limbs = anim.Limbs;

            if (!c.Enabled)
            {
                if (c.IsVisible)
                {
                    c.DoVisibilityCheck(cam);
                    if (!c.IsVisible)
                    {
                        for (int j = 0; j < limbs.Length; j++)
                        {
                            limbs[j].DisableLights();
                        }
                    }
                }
                continue;
            }

            bool isBoss = c.Params != null && c.Params.UseBossHealthBar;
            if (!c.IsVisible && c != controlled && !isBoss && !debugDraw && table != null)
            {
                bool hasSevered = false;
                for (int j = 0; j < limbs.Length; j++)
                {
                    if (limbs[j].IsSevered)
                    {
                        hasSevered = true;
                        break;
                    }
                }

                if (!hasSevered)
                {
                    if (!table.TryGetValue(c, out CharCullMetrics? metrics))
                    {
                        metrics = new CharCullMetrics();
                        table.Add(c, metrics);
                    }

                    Vector2 wp = c.WorldPosition;
                    if (metrics.LimbCount != limbs.Length || (visibilityFrameCounter - metrics.LastRefreshFrame) >= 60)
                    {
                        float sumDiam = 0f;
                        float maxDistPlusExt = 0f;
                        float maxLimbLight = 0f;

                        for (int j = 0; j < limbs.Length; j++)
                        {
                            Limb l = limbs[j];
                            float ext = ConvertUnits.ToDisplayUnits(l.body.GetMaxExtent());
                            sumDiam += ext * 2f;

                            Vector2 lPos = l.WorldPosition;
                            float dx = lPos.X - wp.X;
                            float dy = lPos.Y - wp.Y;
                            float d = MathF.Sqrt(dx * dx + dy * dy) + ext;
                            if (d > maxDistPlusExt) { maxDistPlusExt = d; }

                            foreach (Limb.LimbLight ll in l.LimbLights)
                            {
                                float lr = Math.Max(ll.LightSource.Range, ll.LightSource.TextureRange);
                                if (lr > maxLimbLight) { maxLimbLight = lr; }
                            }
                        }

                        metrics.LimbCount = limbs.Length;
                        metrics.LastRefreshFrame = visibilityFrameCounter;
                        metrics.SumLimbDiameters = sumDiam;
                        metrics.MaxLimbDistPlusExtent = maxDistPlusExt;
                        metrics.MaxLimbLightRange = maxLimbLight;
                    }

                    float equippedLightRange = GetMaxEquippedLightRange(c);
                    float radius = ComputeConservativeCharacterRadius(
                        metrics.SumLimbDiameters,
                        metrics.MaxLimbDistPlusExtent,
                        metrics.MaxLimbLightRange,
                        equippedLightRange);

                    if (ShouldSkipCharacterCoarse(
                        enabled: true,
                        isVisible: false,
                        isControlled: false,
                        isBoss: false,
                        debugDraw: false,
                        hasSeveredLimb: false,
                        worldPos: wp,
                        worldView: worldView,
                        conservativeRadius: radius))
                    {
                        CoarseCulledCharacters++;
                        continue;
                    }
                }
            }

            for (int j = 0; j < limbs.Length; j++)
            {
                limbs[j].body.UpdateDrawPosition();
            }

            bool wasVisible = c.IsVisible;
            c.DoVisibilityCheck(cam);
            if (c.IsVisible != wasVisible)
            {
                if (c.IsVisible)
                {
                    for (int j = 0; j < limbs.Length; j++) { limbs[j].EnableLights(); }
                }
                else
                {
                    for (int j = 0; j < limbs.Length; j++) { limbs[j].DisableLights(); }
                }
            }
        }
        charVisUpdatedThisFrame = true;
    }

    private static IEnumerable<CodeInstruction> Transpile_GameScreen_Draw(IEnumerable<CodeInstruction> instructions)
    {
        var list = new List<CodeInstruction>(instructions);
        FieldInfo? fCharList = typeof(Character).GetField(nameof(Character.CharacterList), AF);
        FieldInfo? fCam = typeof(GameScreen).GetField("cam", AF);
        MethodInfo? mCull = typeof(Submarine).GetMethod(nameof(Submarine.CullEntities), AF, null, new[] { typeof(Camera) }, null);
        MethodInfo? mHelper = typeof(ClientDrawMapAndHudCacheOpt).GetMethod(nameof(UpdateCharactersVisibility), AF);
        if (fCharList == null || fCam == null || mCull == null || mHelper == null) { return list; }

        int startIdx = -1;
        int endIdx = -1;
        for (int i = 0; i < list.Count - 2; i++)
        {
            if (list[i].Calls(mCull) &&
                list[i + 1].opcode == OpCodes.Ldsfld &&
                Equals(list[i + 1].operand, fCharList))
            {
                startIdx = i + 1;
                for (int k = startIdx; k < Math.Min(list.Count, startIdx + 90); k++)
                {
                    if (list[k].opcode == OpCodes.Endfinally)
                    {
                        endIdx = k;
                        break;
                    }
                }
                break;
            }
        }

        if (startIdx >= 0 && endIdx > startIdx)
        {
            var replacement = new[]
            {
                new CodeInstruction(OpCodes.Ldarg_0),
                new CodeInstruction(OpCodes.Ldfld, fCam),
                new CodeInstruction(OpCodes.Call, mHelper)
            };
            replacement[0].labels.AddRange(list[startIdx].labels);
            list.RemoveRange(startIdx, endIdx - startIdx + 1);
            list.InsertRange(startIdx, replacement);
            gameScreenDrawTranspilerApplied = true;
        }

        return list;
    }

    internal static void FastDrawMapCharacters(GameScreen screen, SpriteBatch spriteBatch, bool deformed, bool firstPass)
    {
        Camera cam = screen.Cam;
        if (!deformed && firstPass)
        {
            drawCharsNormalFirst.Clear();
            drawCharsDeformedFirst.Clear();
            drawCharsDeformedLast.Clear();
            drawCharsNormalLast.Clear();

            List<Character> chars = Character.CharacterList;
            for (int i = chars.Count - 1; i >= 0; i--)
            {
                Character c = chars[i];
                if (!c.IsVisible) { continue; }

                bool hasDeform = false;
                Limb[] limbs = c.AnimController.Limbs;
                for (int j = 0; j < limbs.Length; j++)
                {
                    if (limbs[j].DeformSprite != null)
                    {
                        hasDeform = true;
                        break;
                    }
                }

                bool drawLast = c.Params.DrawLast;
                if (!hasDeform)
                {
                    if (!drawLast) { drawCharsNormalFirst.Add(c); }
                    else { drawCharsNormalLast.Add(c); }
                }
                else
                {
                    if (!drawLast) { drawCharsDeformedFirst.Add(c); }
                    else { drawCharsDeformedLast.Add(c); }
                }
            }

            try
            {
                using var _ = ClientDrawCoreOpt.EnterFreshCharacterBodyScope(charVisUpdatedThisFrame);
                for (int i = 0; i < drawCharsNormalFirst.Count; i++)
                {
                    drawCharsNormalFirst[i].Draw(spriteBatch, cam);
                }
            }
            finally
            {
                drawCharsNormalFirst.Clear();
            }
            return;
        }

        List<Character> bucket = deformed
            ? (firstPass ? drawCharsDeformedFirst : drawCharsDeformedLast)
            : drawCharsNormalLast;

        try
        {
            using var _ = ClientDrawCoreOpt.EnterFreshCharacterBodyScope(charVisUpdatedThisFrame);
            for (int i = 0; i < bucket.Count; i++)
            {
                bucket[i].Draw(spriteBatch, cam);
            }
        }
        finally
        {
            bucket.Clear();
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool ShouldSkipGrainEffect(float grainStrength)
    {
        if (canFastDrawMap && grainStrength <= GrainSkipThreshold)
        {
            SkippedGrainPasses++;
            return true;
        }
        return false;
    }

    private static IEnumerable<CodeInstruction> Transpile_GameScreen_DrawMap(IEnumerable<CodeInstruction> instructions, ILGenerator il)
    {
        gameScreenDrawMapTranspilerApplied = false;
        DrawMapNullRtTranspilerApplied = false;
        WaterCopySplitSkipApplied = false;
        if (!PatchSafety.HasOnlyKnownPatches(trackedDrawMapMethod, PatchAllow.LuaCs | PatchAllow.BaroTurboTranspilers))
        {
            canFastDrawMap = false;
            canSkipWaterCopyParticleDraw = false;
            canSkipDeadNullRt = false;
            return instructions;
        }

        var list = new List<CodeInstruction>(instructions);
        MethodInfo? mSubDrawBack = typeof(Submarine).GetMethod(nameof(Submarine.DrawBack), AF, null, new[] { typeof(SpriteBatch), typeof(bool), typeof(Predicate<MapEntity>) }, null);
        MethodInfo? mFastBackNormal = typeof(ClientDrawMapAndHudCacheOpt).GetMethod(nameof(DrawBackNormalStructures), AF);
        MethodInfo? mFastBackBehind = typeof(ClientDrawMapAndHudCacheOpt).GetMethod(nameof(DrawBackBehindSubsStructures), AF);
        MethodInfo? mFastBackNonDeep = typeof(ClientDrawMapAndHudCacheOpt).GetMethod(nameof(DrawBackNonDeepEntities), AF);
        MethodInfo? mFastDrawChars = typeof(ClientDrawMapAndHudCacheOpt).GetMethod(nameof(FastDrawMapCharacters), AF);
        MethodInfo? mGetGrainStrength = typeof(Character).GetProperty(nameof(Character.GrainStrength), AF)?.GetGetMethod(true);
        MethodInfo? mSkipGrain = typeof(ClientDrawMapAndHudCacheOpt).GetMethod(nameof(ShouldSkipGrainEffect), AF);
        FieldInfo? fPosDistortions = typeof(GameScreen).GetField("positionalDistortions", AF);
        MethodInfo? mPosDistCount = fPosDistortions?.FieldType.GetProperty("Count")?.GetGetMethod();
        FieldInfo? fRtMain = typeof(GameScreen).GetField("renderTarget", AF);
        FieldInfo? fRtWater = typeof(GameScreen).GetField("renderTargetWater", AF);
        FieldInfo? fRtFinal = typeof(GameScreen).GetField("renderTargetFinal", AF);
        FieldInfo? fDepthRead = typeof(DepthStencilState).GetField(nameof(DepthStencilState.DepthRead), AF);
        MethodInfo? mSetRt = typeof(GraphicsDevice).GetMethod(nameof(GraphicsDevice.SetRenderTarget), AF, null, new[] { typeof(RenderTarget2D) }, null);
        MethodInfo? mSetDepth = typeof(GraphicsDevice).GetProperty(nameof(GraphicsDevice.DepthStencilState), AF)?.GetSetMethod(true);
        MethodInfo? mRenderWater = typeof(WaterRenderer).GetMethod(nameof(WaterRenderer.RenderWater), AF, null, new[] { typeof(SpriteBatch), typeof(RenderTarget2D), typeof(Camera) }, null);
        MethodInfo? mTrySkipWaterCopyMode = typeof(ClientDrawMapAndHudCacheOpt).GetMethod(nameof(TrySkipWaterCopyMode), AF);
        MethodInfo? mGetWaterRt = typeof(ClientDrawMapAndHudCacheOpt).GetMethod(nameof(GetWaterRenderTargetForDraw), AF);

        int edits = 0;

        if (mSubDrawBack != null && mFastBackNormal != null && mFastBackBehind != null && mFastBackNonDeep != null)
        {
            int drawBackSeen = 0;
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i].Calls(mSubDrawBack))
                {
                    drawBackSeen++;
                    if (drawBackSeen == 1) { list[i].operand = mFastBackNormal; edits++; }
                    else if (drawBackSeen == 2) { list[i].operand = mFastBackBehind; edits++; }
                    else if (drawBackSeen == 3) { list[i].operand = mFastBackNonDeep; edits++; }
                }
            }
        }

        if (mFastDrawChars != null)
        {
            for (int i = 3; i < list.Count; i++)
            {
                if (list[i].opcode == OpCodes.Callvirt &&
                    list[i].operand is MethodInfo mi &&
                    mi.Name.Contains("DrawCharacters", StringComparison.Ordinal) &&
                    list[i - 3].opcode == OpCodes.Ldloc_0)
                {
                    var rep = new[]
                    {
                        new CodeInstruction(OpCodes.Ldarg_0),
                        new CodeInstruction(OpCodes.Ldarg_2),
                        new CodeInstruction(list[i - 2].opcode, list[i - 2].operand),
                        new CodeInstruction(list[i - 1].opcode, list[i - 1].operand),
                        new CodeInstruction(OpCodes.Call, mFastDrawChars)
                    };
                    rep[0].labels.AddRange(list[i - 3].labels);
                    list.RemoveRange(i - 3, 4);
                    list.InsertRange(i - 3, rep);
                    i++;
                    edits++;
                }
            }
        }

        if (mGetGrainStrength != null && mSkipGrain != null)
        {
            for (int i = 3; i < list.Count - 2; i++)
            {
                if (list[i].Calls(mGetGrainStrength) &&
                    (list[i + 1].opcode == OpCodes.Stloc_S || list[i + 1].opcode == OpCodes.Stloc) &&
                    (list[i - 2].opcode == OpCodes.Brfalse || list[i - 2].opcode == OpCodes.Brfalse_S) &&
                    list[i - 2].operand is Label skipGrainLabel)
                {
                    object grainLocal = list[i + 1].operand;
                    OpCode ldLocOp = list[i + 1].opcode == OpCodes.Stloc_S ? OpCodes.Ldloc_S : OpCodes.Ldloc;
                    var inject = new[]
                    {
                        new CodeInstruction(ldLocOp, grainLocal),
                        new CodeInstruction(OpCodes.Call, mSkipGrain),
                        new CodeInstruction(OpCodes.Brtrue, skipGrainLabel)
                    };
                    list.InsertRange(i + 2, inject);
                    edits++;
                    break;
                }
            }
        }

        if (fPosDistortions != null && mPosDistCount != null)
        {
            for (int i = 0; i < list.Count - 1; i++)
            {
                if (list[i].opcode == OpCodes.Ldfld && Equals(list[i].operand, fPosDistortions) &&
                    list[i + 1].opcode == OpCodes.Call &&
                    list[i + 1].operand is MethodInfo anyMi &&
                    anyMi.DeclaringType == typeof(System.Linq.Enumerable) &&
                    anyMi.Name == nameof(System.Linq.Enumerable.Any))
                {
                    list[i + 1].opcode = OpCodes.Callvirt;
                    list[i + 1].operand = mPosDistCount;
                    edits++;
                    break;
                }
            }
        }

        if (fRtMain != null && fRtWater != null && fRtFinal != null && fDepthRead != null &&
            mSetRt != null && mSetDepth != null && mRenderWater != null &&
            mTrySkipWaterCopyMode != null && mGetWaterRt != null)
        {
            int waterCopyStart = -1;
            int airParticlesStart = -1;
            int afterCopyIdx = -1;
            int renderWaterRtFieldIdx = -1;

            for (int i = 0; i < list.Count - 3; i++)
            {
                if (waterCopyStart < 0 &&
                    list[i].opcode == OpCodes.Ldarg_1 &&
                    list[i + 1].opcode == OpCodes.Ldarg_0 &&
                    list[i + 2].opcode == OpCodes.Ldfld && Equals(list[i + 2].operand, fRtWater) &&
                    list[i + 3].Calls(mSetRt))
                {
                    waterCopyStart = i;
                }
                else if (waterCopyStart >= 0 && airParticlesStart < 0 &&
                    list[i].opcode == OpCodes.Ldarg_1 &&
                    list[i + 1].opcode == OpCodes.Ldarg_0 &&
                    list[i + 2].opcode == OpCodes.Ldfld && Equals(list[i + 2].operand, fRtMain) &&
                    list[i + 3].Calls(mSetRt))
                {
                    airParticlesStart = i + 4;
                }
                else if (waterCopyStart >= 0 && afterCopyIdx < 0 &&
                    i + 6 < list.Count &&
                    list[i].opcode == OpCodes.Ldarg_1 &&
                    list[i + 1].opcode == OpCodes.Ldsfld && Equals(list[i + 1].operand, fDepthRead) &&
                    list[i + 2].Calls(mSetDepth) &&
                    list[i + 3].opcode == OpCodes.Ldarg_1 &&
                    list[i + 4].opcode == OpCodes.Ldarg_0 &&
                    list[i + 5].opcode == OpCodes.Ldfld && Equals(list[i + 5].operand, fRtFinal) &&
                    list[i + 6].Calls(mSetRt))
                {
                    afterCopyIdx = i;
                }
                else if (afterCopyIdx >= 0 &&
                    i + 3 < list.Count &&
                    list[i].opcode == OpCodes.Ldfld && Equals(list[i].operand, fRtWater) &&
                    list[i + 3].Calls(mRenderWater))
                {
                    renderWaterRtFieldIdx = i;
                    break;
                }
            }

            if (waterCopyStart >= 0 && airParticlesStart > waterCopyStart && afterCopyIdx > airParticlesStart && renderWaterRtFieldIdx > afterCopyIdx)
            {
                list[renderWaterRtFieldIdx].opcode = OpCodes.Call;
                list[renderWaterRtFieldIdx].operand = mGetWaterRt;

                Label skipAllLabel = il.DefineLabel();
                Label skipCopyOnlyLabel = il.DefineLabel();
                list[afterCopyIdx].labels.Add(skipAllLabel);
                list[airParticlesStart].labels.Add(skipCopyOnlyLabel);
                LocalBuilder locMode = il.DeclareLocal(typeof(WaterCopySkipMode));
                var guard = new[]
                {
                    new CodeInstruction(OpCodes.Ldarg_0),
                    new CodeInstruction(OpCodes.Ldarg_1),
                    new CodeInstruction(OpCodes.Call, mTrySkipWaterCopyMode),
                    new CodeInstruction(OpCodes.Stloc, locMode),
                    new CodeInstruction(OpCodes.Ldloc, locMode),
                    new CodeInstruction(OpCodes.Ldc_I4, (int)WaterCopySkipMode.SkipCopyAndAirParticles),
                    new CodeInstruction(OpCodes.Beq, skipAllLabel),
                    new CodeInstruction(OpCodes.Ldloc, locMode),
                    new CodeInstruction(OpCodes.Ldc_I4, (int)WaterCopySkipMode.SkipCopyOnly),
                    new CodeInstruction(OpCodes.Beq, skipCopyOnlyLabel)
                };
                guard[0].labels.AddRange(list[waterCopyStart].labels);
                list[waterCopyStart].labels.Clear();
                list.InsertRange(waterCopyStart, guard);
                WaterCopySplitSkipApplied = true;
                edits += 2;
            }
        }

        MethodInfo? mRenderLm = typeof(LightManager).GetMethod(
            nameof(LightManager.RenderLightMap),
            AF,
            null,
            new[] { typeof(GraphicsDevice), typeof(SpriteBatch), typeof(Camera), typeof(RenderTarget2D) },
            null);
        MethodInfo? mNullRtHelper = typeof(ClientDrawMapAndHudCacheOpt).GetMethod(nameof(SetNullRenderTargetIfNeeded), AF);
        if (mSetRt != null && mRenderLm != null && mNullRtHelper != null)
        {
            for (int i = 2; i < list.Count - 4; i++)
            {
                if (list[i].Calls(mSetRt) &&
                    list[i - 1].opcode == OpCodes.Ldnull &&
                    list[i - 2].opcode == OpCodes.Ldarg_1)
                {
                    bool followedByRenderLightMap = false;
                    for (int k = i + 1; k < Math.Min(list.Count, i + 14); k++)
                    {
                        if (list[k].Calls(mRenderLm))
                        {
                            followedByRenderLightMap = true;
                            break;
                        }
                    }
                    if (followedByRenderLightMap)
                    {
                        list[i].opcode = OpCodes.Call;
                        list[i].operand = mNullRtHelper;
                        DrawMapNullRtTranspilerApplied = true;
                        edits++;
                        break;
                    }
                }
            }
        }

        gameScreenDrawMapTranspilerApplied = edits > 0;
        return list;
    }

    private static bool Pre_LightManager_DebugDrawVertices(bool __runOriginal)
    {
        if (!__runOriginal || !canFastDebugDrawVertices) { return true; }
        if (!GameMain.DebugDraw)
        {
            SkippedDebugDrawVertices++;
            return false;
        }
        return true;
    }

    private static bool IsEntityInHighlightView(Entity entity, Rectangle worldView)
    {
        if (entity is Item item)
        {
            Rectangle wr = item.WorldRect;
            if (!IsRectOutsideFrustumYUp(wr, worldView, HighlightCullMargin)) { return true; }
            return !IsPointOutsideFrustumYUp(item.WorldPosition, worldView, HighlightCullMargin);
        }
        if (entity is Character c)
        {
            if (c.IsVisible) { return true; }
            return !IsPointOutsideFrustumYUp(c.WorldPosition, worldView, HighlightCullMargin + 400f);
        }
        return !IsPointOutsideFrustumYUp(entity.WorldPosition, worldView, HighlightCullMargin);
    }

    private static bool Pre_LightManager_UpdateHighlights(
        bool __runOriginal,
        LightManager __instance,
        GraphicsDevice graphics,
        SpriteBatch spriteBatch,
        Matrix spriteBatchTransform,
        Camera cam,
        ref bool __result)
    {
        if (!__runOriginal || !canFastUpdateHighlights) { return true; }
        if (GUI.DisableItemHighlights)
        {
            __result = false;
            return false;
        }

        List<Entity> highlighted = LmHighlightedEntities(__instance);
        highlighted.Clear();

        Character? controlled = Character.Controlled;
        if (controlled != null)
        {
            bool allowHighlights = !controlled.IsKeyDown(InputType.Aim);
            Item? rightHand = null;
            Item? leftHand = null;
            CharacterInventory? inv = controlled.Inventory;
            if (inv != null)
            {
                rightHand = inv.GetItemInLimbSlot(InvSlotType.RightHand);
                leftHand = inv.GetItemInLimbSlot(InvSlotType.LeftHand);
                if (leftHand == rightHand) { leftHand = null; }
            }

            if (!allowHighlights)
            {
                if ((rightHand != null && !ItemHasComponentOfType(rightHand, sprayerType)) ||
                    (leftHand != null && !ItemHasComponentOfType(leftHand, sprayerType)))
                {
                    allowHighlights = true;
                }
            }

            if (allowHighlights)
            {
                Rectangle wv = cam.WorldView;
                Item? focusedItem = controlled.FocusedItem;
                if (focusedItem != null && IsEntityInHighlightView(focusedItem, wv))
                {
                    highlighted.Add(focusedItem);
                }
                Character? focusedChar = controlled.FocusedCharacter;
                if (focusedChar != null && IsEntityInHighlightView(focusedChar, wv))
                {
                    highlighted.Add(focusedChar);
                }

                if (rightHand != null)
                {
                    AddEquippedHighlights(rightHand, controlled, wv, highlighted);
                }
                if (leftHand != null)
                {
                    AddEquippedHighlights(leftHand, controlled, wv, highlighted);
                }

                HashSet<MapEntity> mapHighlighted = MapEntityHighlightedEntities(null);
                if (mapHighlighted.Count > 0)
                {
                    foreach (MapEntity me in mapHighlighted)
                    {
                        if (me is Item item && item != focusedItem && IsEntityInHighlightView(item, wv))
                        {
                            highlighted.Add(item);
                        }
                    }
                }
            }
        }

        if (highlighted.Count == 0)
        {
            SkippedHighlightPasses++;
            __result = false;
            return false;
        }

        graphics.SetRenderTarget(__instance.HighlightMap);
        Effect solidEffect = __instance.SolidColorEffect;
        solidEffect.CurrentTechnique = solidEffect.Techniques["SolidColor"];
        solidEffect.Parameters["color"].SetValue(Color.LightBlue.ToVector4());
        solidEffect.CurrentTechnique.Passes[0].Apply();
        DeformableSprite.Effect.CurrentTechnique = DeformableSprite.Effect.Techniques["DeformShaderSolidColor"];
        DeformableSprite.Effect.Parameters["solidColor"].SetValue(Color.LightBlue.ToVector4());
        DeformableSprite.Effect.CurrentTechnique.Passes[0].Apply();

        Item? ctrlFocusedItem = controlled?.FocusedItem;
        bool anyIconStyled = false;

        spriteBatch.Begin(SpriteSortMode.Deferred, BlendState.Additive, samplerState: SamplerState.LinearWrap, effect: solidEffect, transformMatrix: spriteBatchTransform);
        for (int i = 0; i < highlighted.Count; i++)
        {
            Entity e = highlighted[i];
            if (e is Item item)
            {
                if (item.IconStyle != null && (item != ctrlFocusedItem || ctrlFocusedItem == null))
                {
                    anyIconStyled = true;
                }
                else
                {
                    item.Draw(spriteBatch, false, true);
                }
            }
            else if (e is Character ch)
            {
                ch.Draw(spriteBatch, cam);
            }
        }
        spriteBatch.End();

        if (anyIconStyled)
        {
            spriteBatch.Begin(SpriteSortMode.Immediate, BlendState.Additive, samplerState: SamplerState.LinearWrap, effect: solidEffect, transformMatrix: spriteBatchTransform);
            for (int i = 0; i < highlighted.Count; i++)
            {
                if (highlighted[i] is Item item && item.IconStyle != null && (item != ctrlFocusedItem || ctrlFocusedItem == null))
                {
                    solidEffect.Parameters["color"].SetValue(item.IconStyle.Color.ToVector4());
                    solidEffect.CurrentTechnique.Passes[0].Apply();
                    item.Draw(spriteBatch, false, true);
                }
            }
            spriteBatch.End();
        }

        float phase = (float)(Math.Sin(Timing.TotalTime * 3.0f) + 1.0f) / 2.0f;
        Vector4 overlayColor = Color.Black.ToVector4() * MathHelper.Lerp(0.5f, 0.9f, phase);
        solidEffect.Parameters["color"].SetValue(overlayColor);
        solidEffect.CurrentTechnique = solidEffect.Techniques["SolidColorBlur"];
        solidEffect.CurrentTechnique.Passes[0].Apply();
        DeformableSprite.Effect.Parameters["solidColor"].SetValue(overlayColor);
        DeformableSprite.Effect.CurrentTechnique.Passes[0].Apply();

        spriteBatch.Begin(SpriteSortMode.Immediate, BlendState.NonPremultiplied, samplerState: SamplerState.LinearWrap, effect: solidEffect, transformMatrix: spriteBatchTransform);
        for (int i = 0; i < highlighted.Count; i++)
        {
            Entity e = highlighted[i];
            if (e is Item item)
            {
                const float ItemBlurDistance = 0.02f;
                solidEffect.Parameters["blurDistance"].SetValue(ItemBlurDistance);
                item.Draw(spriteBatch, editing: false, back: true, highlightBlurDistance: ItemBlurDistance);
            }
            else if (e is Character ch)
            {
                solidEffect.Parameters["blurDistance"].SetValue(0.0f);
                ch.Draw(spriteBatch, cam);
            }
        }
        spriteBatch.End();

        float lightScale = LmCurrLightMapScale(__instance);
        RenderTarget2D hlMap = __instance.HighlightMap;
        spriteBatch.Begin(blendState: BlendState.NonPremultiplied, samplerState: SamplerState.LinearWrap);
        spriteBatch.Draw(
            LmHighlightRaster(__instance),
            new Rectangle(0, 0, hlMap.Width, hlMap.Height),
            new Rectangle(0, 0, (int)(hlMap.Width / lightScale * 0.5f), (int)(hlMap.Height / lightScale * 0.5f)),
            Color.White * 0.5f);
        spriteBatch.End();

        DeformableSprite.Effect.CurrentTechnique = DeformableSprite.Effect.Techniques["DeformShader"];
        __result = true;
        return false;
    }

    private static void AddEquippedHighlights(Item heldItem, Character controlled, Rectangle worldView, List<Entity> dest)
    {
        List<ItemComponent> comps = heldItem.Components;
        for (int i = 0; i < comps.Count; i++)
        {
            IEnumerable<Entity> eq = comps[i].GetEquippedItemHighlights(controlled);
            foreach (Entity e in eq)
            {
                if (e != null && IsEntityInHighlightView(e, worldView))
                {
                    dest.Add(e);
                }
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsActiveLimbLight(LightSource light) =>
        !light.IsBackground && light.CurrentBrightness > 0.0f && light.ParentBody?.UserData is Limb limb && !limb.HideSprite;

    internal static bool HasActiveLimbLights(LightManager lm)
    {
        List<LightSource> active = LmActiveLights(lm);
        for (int i = 0; i < active.Count; i++)
        {
            if (IsActiveLimbLight(active[i]))
            {
                lastFrameHadLimbLights = true;
                return true;
            }
        }
        lastFrameHadLimbLights = false;
        SkippedEmptyLimbLightPasses++;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool LastFrameHadLimbLights()
    {
        return lastFrameHadLimbLights;
    }

    internal static void DrawLightObstructingCharacters(LightManager lm, SpriteBatch spriteBatch, Camera cam, Matrix spriteBatchTransform)
    {
        lightObstructChars.Clear();
        lightObstructHasDeform.Clear();

        List<Character> chars = Character.CharacterList;
        Character? focusedChar = Character.Controlled?.FocusedCharacter;
        bool anyDeformable = false;
        bool anyNonDeformableOrHeld = false;

        for (int i = 0; i < chars.Count; i++)
        {
            Character c = chars[i];
            if (c.CurrentHull == null || !c.Enabled || !c.IsVisible || c.InvisibleTimer > 0.0f) { continue; }
            if (focusedChar == c) { continue; }

            bool charHasDeform = false;
            bool charHasNonDeform = false;
            Limb[] limbs = c.AnimController.Limbs;
            for (int j = 0; j < limbs.Length; j++)
            {
                if (limbs[j].DeformSprite != null) { charHasDeform = true; }
                else { charHasNonDeform = true; }
            }

            if (charHasDeform) { anyDeformable = true; }
            if (charHasNonDeform || c.Inventory?.GetItemInLimbSlot(InvSlotType.RightHand) != null || c.Inventory?.GetItemInLimbSlot(InvSlotType.LeftHand) != null)
            {
                anyNonDeformableOrHeld = true;
            }

            lightObstructChars.Add(c);
            lightObstructHasDeform.Add(charHasDeform);
        }

        if (lightObstructChars.Count == 0)
        {
            SkippedEmptyDeformLightPasses++;
            return;
        }

        try
        {
            using var _ = ClientDrawCoreOpt.EnterFreshCharacterBodyScope(charVisUpdatedThisFrame);
            if (anyNonDeformableOrHeld)
            {
                Effect solidEffect = lm.SolidColorEffect;
                solidEffect.CurrentTechnique = solidEffect.Techniques["SolidVertexColor"];
                spriteBatch.Begin(SpriteSortMode.Deferred, BlendState.NonPremultiplied, effect: solidEffect, transformMatrix: spriteBatchTransform);
                for (int i = 0; i < lightObstructChars.Count; i++)
                {
                    Character c = lightObstructChars[i];
                    Color hullAmb = c.CurrentHull.AmbientLight;
                    Color lightColor = hullAmb == Color.TransparentBlack
                        ? Color.Black
                        : hullAmb.Multiply(hullAmb.A / 255.0f).Opaque();

                    Limb[] limbs = c.AnimController.Limbs;
                    for (int j = 0; j < limbs.Length; j++)
                    {
                        if (limbs[j].DeformSprite != null) { continue; }
                        limbs[j].Draw(spriteBatch, cam, lightColor);
                    }

                    CharacterInventory? inv = c.Inventory;
                    if (inv != null)
                    {
                        Item? r = inv.GetItemInLimbSlot(InvSlotType.RightHand);
                        if (r != null) { r.Draw(spriteBatch, editing: false, overrideColor: Color.Black); }
                        Item? l = inv.GetItemInLimbSlot(InvSlotType.LeftHand);
                        if (l != null && l != r) { l.Draw(spriteBatch, editing: false, overrideColor: Color.Black); }
                    }
                }
                spriteBatch.End();
            }

            if (anyDeformable)
            {
                spriteBatch.GraphicsDevice.BlendState = BlendState.NonPremultiplied;
                DeformableSprite.Effect.CurrentTechnique = DeformableSprite.Effect.Techniques["DeformShaderSolidVertexColor"];
                DeformableSprite.Effect.CurrentTechnique.Passes[0].Apply();
                spriteBatch.Begin(SpriteSortMode.Deferred, BlendState.NonPremultiplied, transformMatrix: spriteBatchTransform);
                for (int i = 0; i < lightObstructChars.Count; i++)
                {
                    if (!lightObstructHasDeform[i]) { continue; }
                    Character c = lightObstructChars[i];
                    Color hullAmb = c.CurrentHull.AmbientLight;
                    Color lightColor = hullAmb == Color.TransparentBlack
                        ? Color.Black
                        : hullAmb.Multiply(hullAmb.A / 255.0f).Opaque();

                    Limb[] limbs = c.AnimController.Limbs;
                    for (int j = 0; j < limbs.Length; j++)
                    {
                        if (limbs[j].DeformSprite == null) { continue; }
                        limbs[j].Draw(spriteBatch, cam, lightColor);
                    }
                }
                spriteBatch.End();
            }
            else
            {
                SkippedEmptyDeformLightPasses++;
            }
        }
        finally
        {
            lightObstructChars.Clear();
            lightObstructHasDeform.Clear();
        }
    }

    private static bool TryBindNoHaloRenderLightMap()
    {
        noHaloFastActive = false;
        noHaloHasPostfixes = false;

        if (!ThirdPartyModFingerprintGuard.Enabled) { return false; }

        Harmony? h = activeHarmony;
        MethodBase? mRenderLm = trackedRenderLightMap;
        if (h == null || mRenderLm == null) { return false; }

        Patches? info = Harmony.GetPatchInfo(mRenderLm);
        if (info == null) { return false; }
        if (info.Finalizers.Count > 0 || info.ILManipulators.Count > 0) { return false; }
        for (int i = 0; i < info.Transpilers.Count; i++)
        {
            if (!info.Transpilers[i].owner.StartsWith("BaroTurbo.", StringComparison.Ordinal)) { return false; }
        }
        for (int i = 0; i < info.Postfixes.Count; i++)
        {
            string owner = info.Postfixes[i].owner;
            if (!owner.StartsWith("BaroTurbo.", StringComparison.Ordinal) && owner != "LuaCsForBarotrauma.Events") { return false; }
        }

        Patch? noHaloPatch = null;
        for (int i = 0; i < info.Prefixes.Count; i++)
        {
            Patch p = info.Prefixes[i];
            if (p.owner.StartsWith("BaroTurbo.", StringComparison.Ordinal) || p.owner == "LuaCsForBarotrauma.Events") { continue; }
            if (p.owner == "nohalo.mod" && noHaloPatch == null)
            {
                noHaloPatch = p;
                continue;
            }
            return false;
        }

        if (noHaloPatch == null) { return false; }
        MethodInfo? target = noHaloPatch.PatchMethod;
        if (target == null || !target.IsStatic || target.ReturnType != typeof(bool)) { return false; }
        ParameterInfo[] pars = target.GetParameters();
        if (pars.Length != 5 ||
            pars[0].ParameterType != typeof(GraphicsDevice) ||
            pars[1].ParameterType != typeof(SpriteBatch) ||
            pars[2].ParameterType != typeof(Camera) ||
            pars[3].ParameterType != typeof(LightManager) ||
            pars[4].ParameterType != typeof(RenderTarget2D))
        {
            return false;
        }
        bool hasPostfixes = info.Postfixes.Count > 0;
        if (patchedNoHaloRenderLightMap != null &&
            patchedNoHaloRenderLightMap.TryGetTarget(out MethodBase? existing) &&
            ReferenceEquals(existing, target))
        {
            noHaloHasPostfixes = hasPostfixes;
            noHaloFastActive = true;
            return false;
        }

        if (!ThirdPartyModFingerprintGuard.VerifyCSharpMethod("NoHalo::RenderLightMapPrefix", target))
        {
            return false;
        }

        try
        {
            h.Patch(
                target,
                prefix: new HarmonyMethod(typeof(ClientDrawMapAndHudCacheOpt), nameof(Pre_CompleteDarkness_RenderLightMap)) { priority = Priority.First });
            patchedNoHaloRenderLightMap = new WeakReference<MethodBase>(target);
            noHaloHasPostfixes = hasPostfixes;
            noHaloFastActive = true;
            return true;
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.LogWarning($"ClientDrawMapAndHudCacheOpt CompleteDarkness bind failed: {ex.Message}");
            return false;
        }
    }

    private static bool Pre_CompleteDarkness_RenderLightMap(
        GraphicsDevice __0,
        SpriteBatch __1,
        Camera __2,
        LightManager __3,
        RenderTarget2D? __4,
        ref bool __result)
    {
        if (!patched || !noHaloFastActive || __3 == null) { return true; }
        RenderLightMapFast(__3, __0, __1, __2, __4, drawHalo: false, skipNullRtAllowed: !noHaloHasPostfixes && canFastDrawMap);
        NoHaloFastLightFrames++;
        __result = false;
        return false;
    }

    private static void RenderLightMapFast(
        LightManager lm,
        GraphicsDevice graphics,
        SpriteBatch spriteBatch,
        Camera cam,
        RenderTarget2D? backgroundObstructor,
        bool drawHalo,
        bool skipNullRtAllowed)
    {
        if (!lm.LightingEnabled) { return; }

        float targetLightMapScale = GameSettings.CurrentConfig.Graphics.LightMapScale;
        ref float currScale = ref LmCurrLightMapScale(lm);
        if (Math.Abs(currScale - targetLightMapScale) > 0.01f)
        {
            LmCreateRenderTargets(lm, graphics);
        }

        Matrix spriteBatchTransform = cam.Transform * Matrix.CreateScale(new Vector3(targetLightMapScale, targetLightMapScale, 1.0f));
        Matrix transform = cam.ShaderTransform
            * Matrix.CreateOrthographic(GameMain.GraphicsWidth, GameMain.GraphicsHeight, -1, 1) * 0.5f;

        bool highlightsVisible = LmUpdateHighlights(lm, graphics, spriteBatch, spriteBatchTransform, cam);

        Rectangle viewRect = cam.WorldView;
        viewRect.Y -= cam.WorldView.Height;

        ref int recalcCount = ref LmRecalculationCount(lm);
        recalcCount = 0;

        List<LightSource> activeLights = LmActiveLights(lm);
        activeLights.Clear();
        List<LightSource> shadowLights = LmActiveShadowCastingLights(lm);
        shadowLights.Clear();

        List<LightSource> allLights = LmLights(lm);
        Submarine? controlledSub = Character.Controlled?.Submarine;
        bool anyNeedsRecalc = convexHullMutationVersion != lastLightSortHullVersion;
        bool subsPosChanged = loadedSubsPosVersion != lastLightSortSubsVersion;

        for (int i = 0; i < allLights.Count; i++)
        {
            LightSource light = allLights[i];
            if (!light.Enabled) { continue; }
            if ((light.Color.A < 1 || light.Range < 1.0f) && !light.LightSourceParams.OverrideLightSpriteAlpha.HasValue) { continue; }

            if (light.ParentBody != null)
            {
                light.ParentBody.UpdateDrawPosition();
                Vector2 pos = light.ParentBody.DrawPosition + light.OffsetFromBody;
                if (light.ParentSub != null) { pos -= light.ParentSub.DrawPosition; }
                light.Position = pos;
            }

            if (Level.IsPositionAboveLevel(light.WorldPosition)) { continue; }

            float range = light.LightSourceParams.TextureRange;
            Sprite? lightSprite = light.LightSprite;
            if (lightSprite != null)
            {
                float spriteRange = Math.Max(
                    lightSprite.size.X * light.SpriteScale.X * (0.5f + Math.Abs(lightSprite.RelativeOrigin.X - 0.5f)),
                    lightSprite.size.Y * light.SpriteScale.Y * (0.5f + Math.Abs(lightSprite.RelativeOrigin.Y - 0.5f)));
                float targetSize = Math.Max(light.LightTextureTargetSize.X, light.LightTextureTargetSize.Y);
                range = Math.Max(Math.Max(spriteRange, targetSize), range);
            }

            if (!MathUtils.CircleIntersectsRectangle(light.WorldPosition, range, viewRect)) { continue; }

            light.Priority =
                range *
                ((controlledSub != null && light.ParentSub == controlledSub) ? 2.0f : 1.0f) *
                (light.CastShadows ? 10.0f : 1.0f) *
                (light.LightSourceParams.OverrideLightSpriteAlpha ?? (light.Color.A / 255.0f)) *
                light.PriorityMultiplier;

            activeLights.Add(light);
            if (light.CastShadows && light.Range >= 1.0f && light.Color.A >= 1 && light.CurrentBrightness > 0.0f)
            {
                shadowLights.Add(light);
                if (!anyNeedsRecalc)
                {
                    if (light.NeedsRecalculation || light.HullsUpToDate.Count == 0)
                    {
                        anyNeedsRecalc = true;
                    }
                    else if (subsPosChanged && (light.ParentSub == null || DoesSubHaveNearbyOtherSub(light.ParentSub)))
                    {
                        anyNeedsRecalc = true;
                    }
                }
            }
        }

        LmSetActiveLightCount(null, activeLights.Count);

        int visibleLightLimit = GameSettings.CurrentConfig.Graphics.VisibleLightLimit;
        if (shadowLights.Count > visibleLightLimit && Screen.Selected is { IsEditor: false })
        {
            shadowLights.Sort(LightPriorityDescComparer.Instance);
            excessShadowLights.Clear();
            int trimStart = visibleLightLimit < 0 ? 0 : visibleLightLimit;
            for (int i = trimStart; i < shadowLights.Count; i++)
            {
                excessShadowLights.Add(shadowLights[i]);
            }
            int writeIdx = 0;
            int activeCount = activeLights.Count;
            for (int i = 0; i < activeCount; i++)
            {
                LightSource al = activeLights[i];
                if (!excessShadowLights.Contains(al))
                {
                    activeLights[writeIdx++] = al;
                }
            }
            if (writeIdx < activeCount)
            {
                activeLights.RemoveRange(writeIdx, activeCount - writeIdx);
            }
            excessShadowLights.Clear();
        }
        else if (activeLights.Count > 1)
        {
            SkippedLightPrioritySorts++;
        }

        if (activeLights.Count > 1 && anyNeedsRecalc)
        {
            activeLights.Sort(LightRecalcTimeAscComparer.Instance);
        }
        lastLightSortHullVersion = convexHullMutationVersion;
        lastLightSortSubsVersion = loadedSubsPosVersion;

        if (HasActiveLimbLights(lm))
        {
            graphics.SetRenderTarget(lm.LimbLightMap);
            graphics.Clear(Color.Black);
            graphics.BlendState = BlendState.NonPremultiplied;
            spriteBatch.Begin(SpriteSortMode.BackToFront, BlendState.NonPremultiplied, transformMatrix: spriteBatchTransform);
            for (int i = 0; i < activeLights.Count; i++)
            {
                LightSource light = activeLights[i];
                if (IsActiveLimbLight(light))
                {
                    light.DrawSprite(spriteBatch, cam);
                }
            }
            spriteBatch.End();
        }

        BasicEffect lightEffect = LmLightEffect(lm);

        graphics.SetRenderTarget(lm.LightMap);
        graphics.Clear(lm.AmbientLight);
        graphics.BlendState = BlendState.Additive;
        spriteBatch.Begin(SpriteSortMode.Deferred, BlendState.Additive, transformMatrix: spriteBatchTransform);
        Level.Loaded?.BackgroundCreatureManager?.DrawLights(spriteBatch, cam);
        for (int i = 0; i < activeLights.Count; i++)
        {
            LightSource light = activeLights[i];
            if (!light.IsBackground || light.CurrentBrightness <= 0.0f) { continue; }
            light.DrawLightVolume(spriteBatch, lightEffect, transform, recalcCount < 5, ref recalcCount);
            light.DrawSprite(spriteBatch, cam);
        }
        GameMain.ParticleManager.Draw(spriteBatch, true, null, ParticleBlendState.Additive);
        IReadOnlyCollection<IDrawableComponent> drawInLightMap = ItemComponent.DrawInLightMap;
        if (drawInLightMap.Count > 0)
        {
            foreach (IDrawableComponent itemComponent in drawInLightMap)
            {
                itemComponent.Draw(spriteBatch, editing: false);
            }
        }
        spriteBatch.End();

        visibleHullsFlat.Clear();
        List<Hull> allHulls = Hull.HullList;
        Rectangle camView = cam.WorldView;
        int camLeft = camView.X;
        int camRight = camView.Right;
        int camTop = camView.Y;
        int camBottom = camView.Y - camView.Height;
        for (int i = 0; i < allHulls.Count; i++)
        {
            Hull hull = allHulls[i];
            if (hull.IsHidden) { continue; }
            Rectangle hr = hull.Rect;
            Submarine? sub = hull.Submarine;
            int rx = sub == null ? hr.X : (int)(sub.DrawPosition.X + hr.X);
            int ry = sub == null ? hr.Y : (int)(sub.DrawPosition.Y + hr.Y);
            if (rx + hr.Width < camLeft || rx > camRight ||
                ry - hr.Height > camTop || ry < camBottom)
            {
                continue;
            }
            visibleHullsFlat.Add(new VisibleHullDraw(hull, new Rectangle(rx, ry, hr.Width, hr.Height)));
        }
        if (visibleHullsFlat.Count > 0)
        {
            spriteBatch.Begin(SpriteSortMode.Deferred, BlendState.Opaque, transformMatrix: spriteBatchTransform);
            for (int i = 0; i < visibleHullsFlat.Count; i++)
            {
                VisibleHullDraw vh = visibleHullsFlat[i];
                Color amb = vh.Hull.AmbientLight;
                GUI.DrawRectangle(
                    spriteBatch,
                    new Vector2(vh.Rect.X, -vh.Rect.Y),
                    new Vector2(vh.Rect.Width, vh.Rect.Height),
                    amb == Color.TransparentBlack ? Color.Black : amb.Multiply(amb.A / 255.0f),
                    true);
            }
            spriteBatch.End();
            visibleHullsFlat.Clear();
        }

        List<Gap> gaps = Gap.GapList;
        if (gaps.Count > 0)
        {
            Texture2D? gapGlowTex = null;
            Vector2 glowSpriteSize = default;
            float invGlowW = 0f;
            float invGlowH = 0f;
            float glowDiag = 0f;
            float gapViewMinX = 0f;
            float gapViewMaxX = 0f;
            float gapViewMinY = 0f;
            float gapViewMaxY = 0f;

            bool gapBatchOpen = false;
            Color glowColor = default;
            Vector2 glowOrigin = default;
            float totalTime = 0f;

            for (int i = 0; i < gaps.Count; i++)
            {
                Gap gap = gaps[i];
                if (gap.IsRoomToRoom || gap.Open <= 0.0f || gap.ConnectedWall == null) { continue; }

                if (gapGlowTex == null)
                {
                    gapGlowTex = LmGapGlowTexture(lm);
                    glowSpriteSize = new Vector2(gapGlowTex.Width, gapGlowTex.Height);
                    invGlowW = 1.0f / glowSpriteSize.X;
                    invGlowH = 1.0f / glowSpriteSize.Y;
                    glowDiag = MathF.Sqrt(glowSpriteSize.X * glowSpriteSize.X + glowSpriteSize.Y * glowSpriteSize.Y);
                    ComputeCameraViewBounds(cam, out gapViewMinX, out gapViewMaxX, out gapViewMinY, out gapViewMaxY);
                }

                Vector2 gapPos = gap.DrawPosition;
                Rectangle gr = gap.Rect;
                float sx = gr.Width * invGlowW;
                float sy = gr.Height * invGlowH;
                float maxSpriteScale = sx > sy ? sx : sy;
                float radius = glowDiag * maxSpriteScale + 64f;
                if (gapPos.X + radius < gapViewMinX || gapPos.X - radius > gapViewMaxX ||
                    gapPos.Y + radius < gapViewMinY || gapPos.Y - radius > gapViewMaxY)
                {
                    continue;
                }

                if (!gapBatchOpen)
                {
                    spriteBatch.Begin(SpriteSortMode.Deferred, BlendState.Additive, transformMatrix: spriteBatchTransform);
                    Vector3 glowColorHSV = ToolBox.RGBToHSV(lm.AmbientLight);
                    glowColorHSV.Z = Math.Max(glowColorHSV.Z, 0.4f);
                    glowColor = ToolBoxCore.HSVToRGB(glowColorHSV.X, glowColorHSV.Y, glowColorHSV.Z);
                    glowOrigin = glowSpriteSize * 0.5f;
                    totalTime = (float)Timing.TotalTime;
                    gapBatchOpen = true;
                }

                float a = MathHelper.Lerp(0.5f, 1.0f, PerlinNoise.GetPerlin(totalTime * 0.05f, gap.GlowEffectT));
                float scale = MathHelper.Lerp(0.5f, 2.0f, PerlinNoise.GetPerlin(totalTime * 0.01f, gap.GlowEffectT));
                float rot = PerlinNoise.GetPerlin(totalTime * 0.001f, gap.GlowEffectT) * MathHelper.TwoPi;
                Vector2 drawPos = new Vector2(gapPos.X, -gapPos.Y);

                spriteBatch.Draw(
                    gapGlowTex,
                    drawPos,
                    null,
                    glowColor * a,
                    rot,
                    glowOrigin,
                    scale: maxSpriteScale * scale,
                    SpriteEffects.None,
                    layerDepth: 0);
            }

            if (gapBatchOpen)
            {
                spriteBatch.End();
            }
        }

        Effect damageEffect = GameMain.GameScreen.DamageEffect;
        if (backgroundObstructor != null)
        {
            spriteBatch.Begin(SpriteSortMode.Immediate, BlendState.NonPremultiplied, SamplerState.LinearWrap, transformMatrix: Matrix.Identity, effect: damageEffect);
            spriteBatch.Draw(
                backgroundObstructor,
                new Rectangle(0, 0, (int)(GameMain.GraphicsWidth * currScale), (int)(GameMain.GraphicsHeight * currScale)),
                Color.Black);
            spriteBatch.End();
        }
        else
        {
            damageEffect.CurrentTechnique = damageEffect.Techniques["StencilShaderSolidColor"];
            damageEffect.Parameters["solidColor"].SetValue(Color.Black.ToVector4());
            spriteBatch.Begin(SpriteSortMode.Immediate, BlendState.NonPremultiplied, SamplerState.LinearWrap, transformMatrix: spriteBatchTransform, effect: damageEffect);
            Submarine.DrawDamageable(spriteBatch, damageEffect);
            spriteBatch.End();
        }

        graphics.BlendState = BlendState.Additive;

        spriteBatch.Begin(SpriteSortMode.Deferred, BlendState.Additive, transformMatrix: spriteBatchTransform);
        for (int i = 0; i < activeLights.Count; i++)
        {
            LightSource light = activeLights[i];
            if (light.IsBackground || light.ParentBody?.UserData is Limb || light.CurrentBrightness <= 0.0f) { continue; }
            light.DrawSprite(spriteBatch, cam);
        }
        spriteBatch.End();

        if (highlightsVisible)
        {
            spriteBatch.Begin(SpriteSortMode.Deferred, BlendState.Additive);
            spriteBatch.Draw(lm.HighlightMap, Vector2.Zero, Color.White);
            spriteBatch.End();
        }

        if (cam.Zoom > 0.5f)
        {
            DrawLightObstructingCharacters(lm, spriteBatch, cam, spriteBatchTransform);
        }

        DeformableSprite.Effect.CurrentTechnique = DeformableSprite.Effect.Techniques["DeformShader"];
        graphics.BlendState = BlendState.Additive;

        spriteBatch.Begin(SpriteSortMode.Deferred, BlendState.Additive, transformMatrix: spriteBatchTransform);

        if (LastFrameHadLimbLights())
        {
            spriteBatch.Draw(
                lm.LimbLightMap,
                new Rectangle(cam.WorldView.X, -cam.WorldView.Y, cam.WorldView.Width, cam.WorldView.Height),
                Color.White);
        }

        drawAllElectricalDischargers?.Invoke(spriteBatch);

        DrawActiveLightVolumes(graphics, spriteBatch, lightEffect, transform, activeLights, ref recalcCount);

        if (ConnectionPanel.ShouldDebugDrawWiring)
        {
            List<MapEntity> entities = SubVisibleEntities(null) ?? MapEntity.MapEntityList;
            for (int i = 0; i < entities.Count; i++)
            {
                if (entities[i] is Item item && !item.IsHidden && item.GetComponent<Wire>() is Wire wire)
                {
                    wire.DebugDraw(spriteBatch, alpha: 0.4f);
                }
            }
        }

        if (lightEffect.World != transform)
        {
            lightEffect.World = transform;
        }
        GameMain.ParticleManager.Draw(spriteBatch, false, null, ParticleBlendState.Additive);

        if (drawHalo)
        {
            float ambientBrightness = (lm.AmbientLight.R + lm.AmbientLight.B + lm.AmbientLight.G) / 255.0f / 3.0f;
            Color haloColor = Color.White.Multiply(0.3f - ambientBrightness);
            if (haloColor.A > 0)
            {
                Texture2D lightTex = LightSource.LightTexture;
                float scale = 512.0f / lightTex.Width;
                Vector2 origin = new Vector2(lightTex.Width, lightTex.Height) * 0.5f;
                Character? controlled = Character.Controlled;
                if (controlled != null)
                {
                    if (!controlled.Removed)
                    {
                        Vector2 pos = controlled.DrawPosition;
                        spriteBatch.Draw(lightTex, new Vector2(pos.X, -pos.Y), null, haloColor, 0.0f, origin, scale, SpriteEffects.None, 0.0f);
                    }
                }
                else
                {
                    List<Character> chars = Character.CharacterList;
                    for (int i = 0; i < chars.Count; i++)
                    {
                        Character ch = chars[i];
                        if (ch == null || ch.Removed || ch.Submarine == null || ch.IsDead || !ch.IsHuman) { continue; }
                        Vector2 pos = ch.DrawPosition;
                        spriteBatch.Draw(lightTex, new Vector2(pos.X, -pos.Y), null, haloColor, 0.0f, origin, scale, SpriteEffects.None, 0.0f);
                    }
                }
            }
        }

        spriteBatch.End();

        // In GameScreen.DrawMap (the only caller passing backgroundObstructor != null), the next line binds renderTargetBackground.
        if (!skipNullRtAllowed || backgroundObstructor == null || !ReferenceEquals(Screen.Selected, GameMain.GameScreen))
        {
            graphics.SetRenderTarget(null);
        }
        graphics.BlendState = BlendState.NonPremultiplied;
    }

    private static void Pre_LightManager_RenderLightMap()
    {
        RefreshLoadedSubsTransformSnapshot();
        if (!noHaloProbedThisRound)
        {
            noHaloProbedThisRound = true;
            TryBindNoHaloRenderLightMap();
        }
    }

    private static bool Pre_LightManager_RenderLightMap_Fast(
        bool __runOriginal,
        LightManager __instance,
        GraphicsDevice graphics,
        SpriteBatch spriteBatch,
        Camera cam,
        RenderTarget2D? backgroundObstructor)
    {
        if (!__runOriginal || noHaloFastActive || !canFastRenderLightMap || __instance == null)
        {
            return true;
        }
        RenderLightMapFast(__instance, graphics, spriteBatch, cam, backgroundObstructor, drawHalo: true, skipNullRtAllowed: !renderLightMapHasPostfixes && canFastDrawMap);
        return false;
    }

    private static IEnumerable<CodeInstruction> Transpile_LightManager_RenderLightMap(IEnumerable<CodeInstruction> instructions, ILGenerator il)
    {
        var list = new List<CodeInstruction>(instructions);
        MethodInfo? mGetLimbLightMap = typeof(LightManager).GetProperty(nameof(LightManager.LimbLightMap), AF)?.GetGetMethod(true);
        MethodInfo? mGetLightMap = typeof(LightManager).GetProperty(nameof(LightManager.LightMap), AF)?.GetGetMethod(true);
        MethodInfo? mSetRt = typeof(GraphicsDevice).GetMethod(nameof(GraphicsDevice.SetRenderTarget), AF, null, new[] { typeof(RenderTarget2D) }, null);
        MethodInfo? mHasLimbLights = typeof(ClientDrawMapAndHudCacheOpt).GetMethod(nameof(HasActiveLimbLights), AF);
        MethodInfo? mLastHadLimbLights = typeof(ClientDrawMapAndHudCacheOpt).GetMethod(nameof(LastFrameHadLimbLights), AF);
        MethodInfo? mGetSolidEffect = typeof(LightManager).GetProperty(nameof(LightManager.SolidColorEffect), AF)?.GetGetMethod(true);
        MethodInfo? mGetDeformEffect = typeof(DeformableSprite).GetProperty(nameof(DeformableSprite.Effect), AF)?.GetGetMethod(true);
        MethodInfo? mGetDischargers = electricalDischargerType?.GetProperty("List", AF)?.GetGetMethod(true);
        MethodInfo? mDrawObstructChars = typeof(ClientDrawMapAndHudCacheOpt).GetMethod(nameof(DrawLightObstructingCharacters), AF);

        int edits = 0;

        if (mGetLimbLightMap != null && mGetLightMap != null && mSetRt != null && mHasLimbLights != null)
        {
            int limbRtStart = -1;
            int lightMapRtStart = -1;
            for (int i = 0; i < list.Count - 3; i++)
            {
                if (limbRtStart < 0 &&
                    list[i].opcode == OpCodes.Ldarg_1 &&
                    list[i + 1].opcode == OpCodes.Ldarg_0 &&
                    list[i + 2].Calls(mGetLimbLightMap) &&
                    list[i + 3].Calls(mSetRt))
                {
                    limbRtStart = i;
                }
                else if (limbRtStart >= 0 &&
                    list[i].opcode == OpCodes.Ldarg_1 &&
                    list[i + 1].opcode == OpCodes.Ldarg_0 &&
                    list[i + 2].Calls(mGetLightMap) &&
                    list[i + 3].Calls(mSetRt))
                {
                    lightMapRtStart = i;
                    break;
                }
            }

            if (limbRtStart >= 0 && lightMapRtStart > limbRtStart)
            {
                Label skipLimbRtLabel = il.DefineLabel();
                list[lightMapRtStart].labels.Add(skipLimbRtLabel);
                var guard = new[]
                {
                    new CodeInstruction(OpCodes.Ldarg_0),
                    new CodeInstruction(OpCodes.Call, mHasLimbLights),
                    new CodeInstruction(OpCodes.Brfalse, skipLimbRtLabel)
                };
                guard[0].labels.AddRange(list[limbRtStart].labels);
                list[limbRtStart].labels.Clear();
                list.InsertRange(limbRtStart, guard);
                edits++;
            }
        }

        if (mGetLimbLightMap != null && mGetDischargers != null && mLastHadLimbLights != null)
        {
            int drawLimbStart = -1;
            int dischargerStart = -1;
            for (int i = 2; i < list.Count - 4; i++)
            {
                if (list[i].opcode == OpCodes.Ldarg_0 &&
                    list[i + 1].Calls(mGetLimbLightMap) &&
                    list[i - 2].opcode == OpCodes.Ldloc_0)
                {
                    drawLimbStart = i - 2;
                    for (int k = i + 2; k < Math.Min(list.Count, i + 30); k++)
                    {
                        if (list[k].Calls(mGetDischargers))
                        {
                            dischargerStart = k;
                            break;
                        }
                    }
                    break;
                }
            }

            if (drawLimbStart >= 0 && dischargerStart > drawLimbStart)
            {
                Label skipCompositeLabel = il.DefineLabel();
                list[dischargerStart].labels.Add(skipCompositeLabel);
                var guard = new[]
                {
                    new CodeInstruction(OpCodes.Call, mLastHadLimbLights),
                    new CodeInstruction(OpCodes.Brfalse, skipCompositeLabel)
                };
                guard[0].labels.AddRange(list[drawLimbStart].labels);
                list[drawLimbStart].labels.Clear();
                list.InsertRange(drawLimbStart, guard);
                edits++;
            }
        }

        if (mGetSolidEffect != null && mGetDeformEffect != null && mDrawObstructChars != null)
        {
            int obstructStart = -1;
            int obstructEnd = -1;
            for (int i = 1; i < list.Count - 10; i++)
            {
                if (list[i].opcode == OpCodes.Ldarg_0 &&
                    list[i + 1].Calls(mGetSolidEffect) &&
                    list[i + 5].opcode == OpCodes.Ldstr &&
                    Equals(list[i + 5].operand, "SolidVertexColor"))
                {
                    obstructStart = i;
                    for (int k = i + 10; k < Math.Min(list.Count - 4, i + 80); k++)
                    {
                        if (list[k].Calls(mGetDeformEffect) &&
                            list[k + 3].opcode == OpCodes.Ldstr &&
                            Equals(list[k + 3].operand, "DeformShader"))
                        {
                            obstructEnd = k - 1;
                            break;
                        }
                    }
                    break;
                }
            }

            if (obstructStart >= 0 && obstructEnd > obstructStart)
            {
                var rep = new[]
                {
                    new CodeInstruction(OpCodes.Ldarg_0),
                    new CodeInstruction(OpCodes.Ldarg_2),
                    new CodeInstruction(OpCodes.Ldarg_3),
                    new CodeInstruction(OpCodes.Ldloc_1),
                    new CodeInstruction(OpCodes.Call, mDrawObstructChars)
                };
                rep[0].labels.AddRange(list[obstructStart].labels);
                list.RemoveRange(obstructStart, obstructEnd - obstructStart + 1);
                list.InsertRange(obstructStart, rep);
                edits++;
            }
        }

        lightManagerRenderTranspilerApplied = edits > 0;
        return list;
    }

    internal static VertexPositionColor[] CopyShadowVerticesToBuffer(List<VertexPositionColor> list)
    {
        Func<List<VertexPositionColor>, VertexPositionColor[]>? getter = getShadowListItems;
        if (getter != null)
        {
            ZeroAllocLosPasses++;
            return getter(list);
        }

        int count = list.Count;
        if (losShadowVertBuf.Length < count)
        {
            int newCap = Math.Max(512, losShadowVertBuf.Length == 0 ? 1024 : losShadowVertBuf.Length * 2);
            while (newCap < count) { newCap *= 2; }
            losShadowVertBuf = new VertexPositionColor[newCap];
        }
        CollectionsMarshal.AsSpan(list).CopyTo(losShadowVertBuf);
        ZeroAllocLosPasses++;
        return losShadowVertBuf;
    }

    internal static VertexPositionTexture[] CopyPenumbraVerticesToBuffer(List<VertexPositionTexture> list)
    {
        Func<List<VertexPositionTexture>, VertexPositionTexture[]>? getter = getPenumbraListItems;
        if (getter != null)
        {
            return getter(list);
        }

        int count = list.Count;
        if (losPenumbraVertBuf.Length < count)
        {
            int newCap = Math.Max(512, losPenumbraVertBuf.Length == 0 ? 1024 : losPenumbraVertBuf.Length * 2);
            while (newCap < count) { newCap *= 2; }
            losPenumbraVertBuf = new VertexPositionTexture[newCap];
        }
        CollectionsMarshal.AsSpan(list).CopyTo(losPenumbraVertBuf);
        return losPenumbraVertBuf;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void SetNullRenderTargetIfNeeded(GraphicsDevice graphics, RenderTarget2D? rt)
    {
        if (rt == null &&
            canSkipDeadNullRt &&
            ReferenceEquals(Screen.Selected, GameMain.GameScreen) &&
            GameMain.LightManager is { LightingEnabled: true })
        {
            SkippedDeadNullRenderTargets++;
            return;
        }
        graphics.SetRenderTarget(rt);
    }

    private static IEnumerable<CodeInstruction> Transpile_LightManager_UpdateObstructVision(IEnumerable<CodeInstruction> instructions)
    {
        var list = new List<CodeInstruction>(instructions);
        MethodInfo? mShadowToArray = typeof(List<VertexPositionColor>).GetMethod(nameof(List<VertexPositionColor>.ToArray), Type.EmptyTypes);
        MethodInfo? mPenumbraToArray = typeof(List<VertexPositionTexture>).GetMethod(nameof(List<VertexPositionTexture>.ToArray), Type.EmptyTypes);
        MethodInfo? mCopyShadow = typeof(ClientDrawMapAndHudCacheOpt).GetMethod(nameof(CopyShadowVerticesToBuffer), AF);
        MethodInfo? mCopyPenumbra = typeof(ClientDrawMapAndHudCacheOpt).GetMethod(nameof(CopyPenumbraVerticesToBuffer), AF);
        MethodInfo? mSetRt = typeof(GraphicsDevice).GetMethod(nameof(GraphicsDevice.SetRenderTarget), AF, null, new[] { typeof(RenderTarget2D) }, null);
        MethodInfo? mNullRtHelper = typeof(ClientDrawMapAndHudCacheOpt).GetMethod(nameof(SetNullRenderTargetIfNeeded), AF);

        if (mShadowToArray != null && mPenumbraToArray != null && mCopyShadow != null && mCopyPenumbra != null)
        {
            int edits = 0;
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i].Calls(mShadowToArray))
                {
                    list[i].opcode = OpCodes.Call;
                    list[i].operand = mCopyShadow;
                    edits++;
                }
                else if (list[i].Calls(mPenumbraToArray))
                {
                    list[i].opcode = OpCodes.Call;
                    list[i].operand = mCopyPenumbra;
                    edits++;
                }
            }
            lightManagerLosTranspilerApplied = edits == 2;
        }

        if (mSetRt != null && mNullRtHelper != null)
        {
            for (int i = list.Count - 1; i >= 2; i--)
            {
                if (list[i].Calls(mSetRt) &&
                    list[i - 1].opcode == OpCodes.Ldnull &&
                    list[i - 2].opcode == OpCodes.Ldarg_1)
                {
                    list[i].opcode = OpCodes.Call;
                    list[i].operand = mNullRtHelper;
                    LosNullRtTranspilerApplied = true;
                    break;
                }
            }
        }

        return list;
    }

    private static bool Pre_ConvexHull_GetHullsInRange(
        bool __runOriginal,
        Vector2 position,
        float range,
        Submarine? ParentSub,
        ref object __result)
    {
        if (!__runOriginal || !canFastGetHullsInRange || createConvexHullList == null || clearConvexHullList == null || getHullListsCount == null || getHullListSubmarine == null || appendMatchingConvexHulls == null)
        {
            return true;
        }

        losHullsBufObj ??= createConvexHullList();
        clearConvexHullList(losHullsBufObj);

        int hullListsCount = getHullListsCount();
        for (int i = 0; i < hullListsCount; i++)
        {
            Submarine? listSub = getHullListSubmarine(i);
            Vector2 lightPos = position;

            if (ParentSub == null)
            {
                if (listSub == null)
                {
                    appendMatchingConvexHulls(losHullsBufObj, i, lightPos, range);
                }
                else
                {
                    Rectangle subBorders = listSub.Borders;
                    subBorders.Y -= subBorders.Height;
                    if (!MathUtils.CircleIntersectsRectangle(lightPos - listSub.WorldPosition, range, subBorders)) { continue; }
                    lightPos -= listSub.WorldPosition - listSub.HiddenSubPosition;
                    appendMatchingConvexHulls(losHullsBufObj, i, lightPos, range);
                }
            }
            else
            {
                if (listSub == null) { continue; }
                if (listSub == ParentSub)
                {
                    appendMatchingConvexHulls(losHullsBufObj, i, lightPos, range);
                }
                else
                {
                    lightPos -= (listSub.Position - ParentSub.Position);
                    Rectangle subBorders = listSub.Borders;
                    subBorders.Location += listSub.HiddenSubPosition.ToPoint() - new Point(0, subBorders.Height);
                    if (!MathUtils.CircleIntersectsRectangle(lightPos, range, subBorders)) { continue; }
                    appendMatchingConvexHulls(losHullsBufObj, i, lightPos, range);
                }
            }
        }

        __result = losHullsBufObj;
        return false;
    }

    private static void Post_ConvexHull_BumpVersion()
    {
        convexHullMutationVersion++;
    }

    private static void RefreshLoadedSubsTransformSnapshot()
    {
        List<Submarine> subs = Submarine.Loaded;
        int n = subs.Count;
        bool changed = n != lastLoadedSubsCount;

        if (cachedSubs.Length < n)
        {
            int cap = Math.Max(4, n);
            cachedSubs = new Submarine?[cap];
            cachedSubPositions = new Vector2[cap];
            cachedSubHiddenPositions = new Vector2[cap];
            cachedSubBorders = new Rectangle[cap];
            cachedSubHasNearbyOther = new bool[cap];
            changed = true;
        }

        for (int i = 0; i < n; i++)
        {
            Submarine s = subs[i];
            Vector2 pos = s.Position;
            Vector2 hidden = s.HiddenSubPosition;
            Rectangle borders = s.Borders;
            if (!ReferenceEquals(cachedSubs[i], s) || cachedSubPositions[i] != pos || cachedSubHiddenPositions[i] != hidden || cachedSubBorders[i] != borders)
            {
                changed = true;
                cachedSubs[i] = s;
                cachedSubPositions[i] = pos;
                cachedSubHiddenPositions[i] = hidden;
                cachedSubBorders[i] = borders;
            }
        }

        for (int i = n; i < lastLoadedSubsCount && i < cachedSubs.Length; i++)
        {
            cachedSubs[i] = null;
            cachedSubHasNearbyOther[i] = false;
        }

        if (changed)
        {
            lastLoadedSubsCount = n;
            loadedSubsPosVersion++;

            for (int i = 0; i < n; i++)
            {
                bool nearby = false;
                if (n > 1)
                {
                    Rectangle bi = cachedSubBorders[i];
                    float iLeft = bi.X + cachedSubPositions[i].X - NearbySubBorderMargin;
                    float iRight = bi.Right + cachedSubPositions[i].X + NearbySubBorderMargin;
                    float iTop = bi.Y + cachedSubPositions[i].Y + NearbySubBorderMargin;
                    float iBottom = (bi.Y - bi.Height) + cachedSubPositions[i].Y - NearbySubBorderMargin;

                    for (int j = 0; j < n; j++)
                    {
                        if (i == j) { continue; }
                        Rectangle bj = cachedSubBorders[j];
                        float jLeft = bj.X + cachedSubPositions[j].X;
                        float jRight = bj.Right + cachedSubPositions[j].X;
                        float jTop = bj.Y + cachedSubPositions[j].Y;
                        float jBottom = (bj.Y - bj.Height) + cachedSubPositions[j].Y;

                        if (iRight >= jLeft && iLeft <= jRight && iTop >= jBottom && iBottom <= jTop)
                        {
                            nearby = true;
                            break;
                        }
                    }
                }
                cachedSubHasNearbyOther[i] = nearby;
            }
        }
    }

    private static bool DoesSubHaveNearbyOtherSub(Submarine sub)
    {
        for (int i = 0; i < lastLoadedSubsCount; i++)
        {
            if (ReferenceEquals(cachedSubs[i], sub))
            {
                return cachedSubHasNearbyOther[i];
            }
        }
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool CanSkipLightHullCheck(
        bool cacheValid,
        bool hasUpToDateHulls,
        int cachedHullVersion,
        int currentHullVersion,
        int cachedLoadedSubsCount,
        int currentLoadedSubsCount,
        int cachedSubPosVersion,
        int currentSubPosVersion,
        bool sameParentSub,
        bool parentSubIsNonNull,
        bool parentSubHasNearbyOther,
        bool cachedHadNoOtherSubHulls,
        Vector2 cachedPos,
        Vector2 currentPos,
        float cachedRange,
        float currentRange,
        float cachedRot,
        float currentRot,
        float cachedLastRecalc,
        float currentLastRecalc)
    {
        if (!cacheValid || !hasUpToDateHulls) { return false; }
        if (cachedHullVersion != currentHullVersion) { return false; }
        if (cachedLoadedSubsCount != currentLoadedSubsCount) { return false; }
        if (!sameParentSub) { return false; }
        if (cachedPos != currentPos || cachedRange != currentRange || cachedRot != currentRot) { return false; }
        if (cachedLastRecalc != currentLastRecalc) { return false; }

        if (parentSubIsNonNull && (!parentSubHasNearbyOther && cachedHadNoOtherSubHulls))
        {
            return true;
        }
        return cachedSubPosVersion == currentSubPosVersion;
    }

    private static bool Pre_LightSource_CheckConvexHullsInRange(bool __runOriginal, LightSource __instance, out bool __state)
    {
        __state = false;
        if (!__runOriginal || !canFastCheckConvexHulls || lightHullCaches == null) { return true; }

        if (lightHullCaches.TryGetValue(__instance, out LightHullCache? cache))
        {
            Submarine? parentSub = __instance.ParentSub;
            bool nearbyOther = parentSub != null && DoesSubHaveNearbyOtherSub(parentSub);
            if (CanSkipLightHullCheck(
                cacheValid: cache.Valid,
                hasUpToDateHulls: __instance.HullsUpToDate.Count > 0,
                cachedHullVersion: cache.HullMutationVersion,
                currentHullVersion: convexHullMutationVersion,
                cachedLoadedSubsCount: cache.LoadedSubsCount,
                currentLoadedSubsCount: Submarine.Loaded.Count,
                cachedSubPosVersion: cache.LoadedSubsPosVersion,
                currentSubPosVersion: loadedSubsPosVersion,
                sameParentSub: ReferenceEquals(cache.ParentSub, parentSub),
                parentSubIsNonNull: parentSub != null,
                parentSubHasNearbyOther: nearbyOther,
                cachedHadNoOtherSubHulls: cache.HadNoOtherSubHulls,
                cachedPos: cache.LightPos,
                currentPos: __instance.Position,
                cachedRange: cache.TextureRange,
                currentRange: __instance.TextureRange,
                cachedRot: cache.Rotation,
                currentRot: __instance.Rotation,
                cachedLastRecalc: cache.LastRecalcTime,
                currentLastRecalc: __instance.LastRecalculationTime))
            {
                CachedLightHullChecks++;
                return false;
            }
        }

        __state = true;
        return true;
    }

    private static void Post_LightSource_CheckConvexHullsInRange(LightSource __instance, bool __state)
    {
        if (!__state || !canFastCheckConvexHulls || lightHullCaches == null || lightHasOtherSubHulls == null) { return; }

        if (!lightHullCaches.TryGetValue(__instance, out LightHullCache? cache))
        {
            cache = new LightHullCache();
            lightHullCaches.Add(__instance, cache);
        }

        cache.HullMutationVersion = convexHullMutationVersion;
        cache.LoadedSubsCount = Submarine.Loaded.Count;
        cache.LoadedSubsPosVersion = loadedSubsPosVersion;
        cache.ParentSub = __instance.ParentSub;
        cache.LightPos = __instance.Position;
        cache.TextureRange = __instance.TextureRange;
        cache.Rotation = __instance.Rotation;
        cache.LastRecalcTime = __instance.LastRecalculationTime;
        cache.HadNoOtherSubHulls = !lightHasOtherSubHulls(__instance);
        cache.Valid = __instance.HullsUpToDate.Count > 0;
    }

    private static bool Pre_SpeechBubbleManager_DrawSpeechBubbles(bool __runOriginal)
    {
        if (!__runOriginal || !canFastSpeechBubbles) { return true; }
        if (SpeechBubbleManager.SpeechBubbles.Count == 0)
        {
            SkippedEmptySpeechBubbles++;
            return false;
        }
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static float WrapWaterParticleOffset(float value, float period)
    {
        if (period <= 0f) { return value; }
        float r = value % period;
        if (r > 0f) { r -= period; }
        if (r <= -period) { r += period; }
        return r == 0f ? 0f : r;
    }

    private static bool Pre_LevelGenerationParams_DrawWaterParticles(
        bool __runOriginal,
        LevelGenerationParams __instance,
        SpriteBatch spriteBatch,
        Camera cam,
        Vector2 offset)
    {
        if (!__runOriginal || !canFastWaterParticles) { return true; }

        Sprite? waterSprite = __instance.WaterParticles;
        if (waterSprite == null || cam.Zoom <= 0.05f || __instance.WaterParticleColor.A == 0)
        {
            FastWaterParticleDraws++;
            return false;
        }

        Texture2D? tex = waterSprite.Texture;
        if (tex == null) { return false; }

        Rectangle srcRect = waterSprite.SourceRect;
        bool canSingleQuadWrap = srcRect.X == 0 && srcRect.Y == 0
            && srcRect.Width == tex.Width && srcRect.Height == tex.Height
            && SpriteRotationField(waterSprite) == 0f && waterSprite.effects == SpriteEffects.None;

        float textureScale = __instance.WaterParticleScale;
        Vector2 textureSize = new Vector2(tex.Width, tex.Height);
        Rectangle worldView = cam.WorldView;
        Vector2 origin = new Vector2(worldView.X, -worldView.Y);
        Vector2 viewSize = new Vector2(worldView.Width, worldView.Height);
        offset -= origin;
        Color baseColor = __instance.WaterParticleColor;

        for (int i = 0; i < 4; i++)
        {
            float scale = 1f - i * 0.2f;
            float alpha = MathUtils.InverseLerp(0.05f, 0.1f, cam.Zoom * scale);
            if (alpha == 0f) { continue; }

            Vector2 newOffset = offset * scale;
            newOffset += viewSize * ((1f - scale) * 0.5f);
            newOffset.X -= 256f * i;
            newOffset.Y -= 256f * i;

            float newTextureScale = scale * textureScale;
            Vector2 newSize = textureSize * scale;
            newOffset.X = WrapWaterParticleOffset(newOffset.X, newSize.X);
            newOffset.Y = WrapWaterParticleOffset(newOffset.Y, newSize.Y);

            Vector2 drawPos = origin + newOffset;
            Vector2 targetSize = viewSize - newOffset;
            Color layerColor = baseColor * alpha;

            if (canSingleQuadWrap && newTextureScale > 0.0001f)
            {
                int wrapW = (int)MathF.Ceiling(targetSize.X / newTextureScale);
                int wrapH = (int)MathF.Ceiling(targetSize.Y / newTextureScale);
                if (wrapW > 0 && wrapH > 0)
                {
                    spriteBatch.Draw(
                        texture: tex,
                        position: drawPos,
                        sourceRectangle: new Rectangle(0, 0, wrapW, wrapH),
                        color: layerColor,
                        rotation: 0f,
                        origin: Vector2.Zero,
                        scale: new Vector2(newTextureScale),
                        effects: SpriteEffects.None,
                        layerDepth: waterSprite.Depth);
                }
            }
            else
            {
                waterSprite.DrawTiled(
                    spriteBatch,
                    drawPos,
                    targetSize,
                    color: layerColor,
                    textureScale: new Vector2(newTextureScale));
            }
        }

        FastWaterParticleDraws++;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void RecordHudBypass(HudBypassReason reason)
    {
        HudCacheBypasses++;
        hudBypassReasons[(int)reason]++;
    }

    internal static HudCacheAction EvaluateHudCacheDecision(in HudCacheDecisionInput input, ref HudCacheSnapshot prev)
    {
        return EvaluateHudCacheDecision(in input, ref prev, out _);
    }

    internal static HudCacheAction EvaluateHudCacheDecision(in HudCacheDecisionInput input, ref HudCacheSnapshot prev, out HudBypassReason bypassReason)
    {
        bypassReason = HudBypassReason.None;
        if (!input.Enabled) { bypassReason = HudBypassReason.Disabled; }
        else if (!input.PatchSafe) { bypassReason = HudBypassReason.ExtPatch; }
        else if (input.IncompatibleModDetected) { bypassReason = HudBypassReason.IncompatMod; }
        else if (!input.IsGameScreen) { bypassReason = HudBypassReason.NotGameScreen; }
        else if (input.IsPaused) { bypassReason = HudBypassReason.Paused; }
        else if (input.DisableHud) { bypassReason = HudBypassReason.DisableHud; }
        else if (input.InputBlockingMenuOpen) { bypassReason = HudBypassReason.InputMenu; }
        else if (input.ScreenChanged) { bypassReason = HudBypassReason.ScreenChanged; }
        else if (input.HasModalMessageBox) { bypassReason = HudBypassReason.ModalBox; }
        else if (input.ShowPerfOrDebug) { bypassReason = HudBypassReason.PerfOrDebug; }
        else if (input.HasWorldMessages) { bypassReason = HudBypassReason.WorldMessages; }
        else if (input.IsSavingIndicatorVisible) { bypassReason = HudBypassReason.SavingIndicator; }
        else if (input.HasSpecialBlendItemHud) { bypassReason = HudBypassReason.SpecialBlendItem; }
        else if (input.HealthWindowOpen) { bypassReason = HudBypassReason.HealthWindow; }
        else if (!input.BackbufferBound) { bypassReason = HudBypassReason.NonBackbuffer; }
        else if (input.ViewportWidth <= 0 || input.ViewportHeight <= 0) { bypassReason = HudBypassReason.InvalidViewport; }

        if (bypassReason != HudBypassReason.None)
        {
            prev.Valid = false;
            prev.MouseOn = null;
            return HudCacheAction.Bypass;
        }

        bool dirty = input.ExplicitDirty
            || !prev.Valid
            || !input.HasValidRt
            || prev.SimTickEpoch != input.SimTickEpoch
            || prev.ViewportWidth != input.ViewportWidth
            || prev.ViewportHeight != input.ViewportHeight
            || prev.BackbufferFormat != input.BackbufferFormat
            || ((input.MouseOn != null || prev.MouseOn != null) && (prev.MouseX != input.MouseX || prev.MouseY != input.MouseY))
            || input.AnyMouseButtonDown
            || prev.ScrollWheel != input.ScrollWheel
            || prev.HorizontalScrollWheel != input.HorizontalScrollWheel
            || (input.HasKeyboardSubscriber && (input.AnyKeyboardKeyDown || prev.KeyboardStateHash != input.KeyboardStateHash))
            || !ReferenceEquals(prev.MouseOn, input.MouseOn)
            || input.HasKeyboardSubscriber
            || input.ActiveDragOrResize
            || prev.UiScale != input.UiScale
            || prev.HudScale != input.HudScale
            || (input.ShowFps && prev.RoundedFps != input.RoundedFps)
            || prev.ScreenOverlayColor != input.ScreenOverlayColor;

        if (!dirty)
        {
            return HudCacheAction.CompositeCached;
        }

        prev.Valid = true;
        prev.SimTickEpoch = input.SimTickEpoch;
        prev.ViewportWidth = input.ViewportWidth;
        prev.ViewportHeight = input.ViewportHeight;
        prev.BackbufferFormat = input.BackbufferFormat;
        prev.MouseX = input.MouseX;
        prev.MouseY = input.MouseY;
        prev.ScrollWheel = input.ScrollWheel;
        prev.HorizontalScrollWheel = input.HorizontalScrollWheel;
        prev.KeyboardStateHash = input.KeyboardStateHash;
        prev.MouseOn = input.MouseOn;
        prev.UiScale = input.UiScale;
        prev.HudScale = input.HudScale;
        prev.RoundedFps = input.RoundedFps;
        prev.ScreenOverlayColor = input.ScreenOverlayColor;
        return HudCacheAction.RenderAndComposite;
    }

    private static bool ItemHasComponentOfType(Item? item, Type? componentType)
    {
        if (item == null || item.Removed || componentType == null) { return false; }
        List<ItemComponent> comps = item.Components;
        for (int i = 0; i < comps.Count; i++)
        {
            if (componentType.IsInstanceOfType(comps[i])) { return true; }
        }
        return false;
    }

    private static bool ItemHasSpecialBlendHud(Item? item)
    {
        if (item == null || item.Removed) { return false; }
        List<ItemComponent> comps = item.Components;
        for (int i = 0; i < comps.Count; i++)
        {
            ItemComponent comp = comps[i];
            if (comp is MiniMap || (sonarType != null && sonarType.IsInstanceOfType(comp))) { return true; }
        }
        return false;
    }

    private static bool HasActiveSpecialBlendItemHud(Character? controlled)
    {
        if (controlled == null) { return false; }
        if (ItemHasSpecialBlendHud(controlled.SelectedItem)) { return true; }
        if (ItemHasSpecialBlendHud(controlled.SelectedSecondaryItem)) { return true; }
        CharacterInventory? inv = controlled.Inventory;
        if (inv != null)
        {
            Item? r = inv.GetItemInLimbSlot(InvSlotType.RightHand);
            if (ItemHasSpecialBlendHud(r)) { return true; }
            Item? l = inv.GetItemInLimbSlot(InvSlotType.LeftHand);
            if (l != r && ItemHasSpecialBlendHud(l)) { return true; }
        }
        return false;
    }

    private static bool HasModalMessageBox()
    {
        List<GUIComponent> boxes = GUIMessageBox.MessageBoxes;
        for (int i = 0; i < boxes.Count; i++)
        {
            if (boxes[i] is not GUIMessageBox { MessageBoxType: GUIMessageBox.Type.InGame or GUIMessageBox.Type.Hint or GUIMessageBox.Type.Tutorial }) { return true; }
        }
        return false;
    }

    // [Karto] These hang on a spot in the world, so they move with the camera between two ticks.
    private static bool HasWorldMessages()
    {
        for (int i = 0; i < guiMessages!.Count; i++)
        {
            if (guiMessages[i] is { } message && isWorldMessage!(message)) { return true; }
        }
        return false;
    }

    internal static BlendState CreatePremultipliedOverBlendState()
    {
        return new BlendState
        {
            ColorSourceBlend = Blend.One,
            ColorDestinationBlend = Blend.InverseSourceAlpha,
            AlphaSourceBlend = Blend.One,
            AlphaDestinationBlend = Blend.InverseSourceAlpha,
            ColorBlendFunction = BlendFunction.Add,
            AlphaBlendFunction = BlendFunction.Add
        };
    }

    private static void Post_ParticleManager_UpdateTransforms(ParticleManager __instance)
    {
        int count = PmParticleCount(__instance);
        lastScannedParticleManager = __instance;
        lastScannedParticleCount = count;

        Camera? cam = GameMain.GameScreen?.Cam;
        bool hasCam = cam != null;
        Rectangle camView = hasCam ? cam!.WorldView : Rectangle.Empty;
        lastScannedHasCamera = hasCam;
        lastScannedWorldView = camView;

        if (count <= 0)
        {
            particleBucketMask = 0;
            particleVisibleBucketMask = 0;
            hasWaterVisibleParticle = false;
            particleBucketMaskValid = true;
            return;
        }

        float waveMarginX = hasCam ? Math.Max(64f, 0.02f * camView.Width) : 64f;
        float waveMarginY = hasCam ? Math.Max(64f, 0.02f * camView.Height) : 64f;

        Particle[] arr = PmParticles(__instance);
        int limit = Math.Min(count, arr.Length);
        int mask = 0;
        int visibleMask = 0;
        bool waterVisible = false;

        for (int i = 0; i < limit; i++)
        {
            Particle? p = arr[i];
            if (p == null) { continue; }
            int b = (int)p.BlendState;
            if ((uint)b > 1u)
            {
                mask = -1;
                visibleMask = -1;
                waterVisible = true;
                break;
            }
            ParticleDrawOrder order = p.DrawOrder;
            int bgBit = order == ParticleDrawOrder.Background ? 1 : 0;
            Hull? hull = p.CurrentHull;
            int locBits = order == ParticleDrawOrder.Foreground
                ? ((1 << 0) | (1 << 2))
                : (hull == null ? (1 << 0) : (1 << 2));
            locBits <<= bgBit;
            ParticlePrefab.DrawTargetType dt = p.DrawTarget;
            int pMask = 0;
            if ((dt & ParticlePrefab.DrawTargetType.Air) != 0) { pMask |= locBits; }
            if ((dt & ParticlePrefab.DrawTargetType.Water) != 0) { pMask |= locBits << 4; }
            int shifted = pMask << (b << 3);
            mask |= shifted;

            if (ParticleStartDelay(p) > 0.0f) { continue; }

            if (!hasCam)
            {
                visibleMask |= shifted;
                if ((shifted & WaterCopyNeededMask) != 0) { waterVisible = true; }
                continue;
            }

            Vector2 worldPos = ParticleDrawPosition(p);
            Submarine? sub = hull?.Submarine;
            if (sub != null) { worldPos += sub.DrawPosition; }

            float maxDim = 64f;
            List<Sprite>? sprites = p.Prefab?.Sprites;
            int si = ParticleSpriteIndex(p);
            if (sprites != null && (uint)si < (uint)sprites.Count)
            {
                Sprite? sp = sprites[si];
                if (sp != null)
                {
                    maxDim = sp.size.X > sp.size.Y ? sp.size.X : sp.size.Y;
                }
            }
            Vector2 pSize = p.Size;
            float maxScale = Math.Max(Math.Abs(pSize.X), Math.Abs(pSize.Y));
            float radius = maxDim * maxScale + 32f;

            if (IsPointOutsideFrustumYUp(worldPos, camView, radius))
            {
                continue;
            }

            visibleMask |= shifted;
            if (!waterVisible && (shifted & WaterCopyNeededMask) != 0)
            {
                if (hull == null || HullUpdate(hull))
                {
                    waterVisible = true;
                }
                else
                {
                    Rectangle hRect = hull.Rect;
                    Vector2 hOffset = sub != null ? sub.DrawPosition : Vector2.Zero;
                    float hLeft = hRect.X + hOffset.X;
                    float hRight = hLeft + hRect.Width;
                    float hTop = hRect.Y + hOffset.Y;
                    float hBottom = hTop - hRect.Height;
                    float safeX = radius + waveMarginX;
                    float safeY = radius + waveMarginY;
                    if (worldPos.X - safeX <= hLeft || worldPos.X + safeX >= hRight ||
                        worldPos.Y - safeY <= hBottom || worldPos.Y + safeY >= hTop)
                    {
                        waterVisible = true;
                    }
                }
            }
        }

        particleBucketMask = mask;
        particleVisibleBucketMask = visibleMask;
        hasWaterVisibleParticle = waterVisible;
        particleBucketMaskValid = true;
    }

    private static void Post_ParticleManager_CreateParticle()
    {
        particleBucketMaskValid = false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int BuildParticleQueryMask(bool inWater, bool? inSub, ParticleBlendState blendState, bool? background)
    {
        int b = (int)blendState;
        if ((uint)b > 1u) { return -1; }
        int bgMask = !background.HasValue ? 0b11 : (background.Value ? 0b10 : 0b01);
        int locMask = !inSub.HasValue
            ? ((bgMask << 0) | (bgMask << 2))
            : (inSub.Value ? (bgMask << 2) : (bgMask << 0));
        return locMask << ((inWater ? 4 : 0) + (b << 3));
    }

    private static bool Pre_ParticleManager_Draw(
        bool __runOriginal,
        ParticleManager __instance,
        bool inWater,
        bool? inSub,
        ParticleBlendState blendState,
        bool? background)
    {
        if (!__runOriginal || !canFastParticleDraw) { return true; }
        int count = PmParticleCount(__instance);
        if (count <= 0)
        {
            SkippedEmptyParticleDraws++;
            return false;
        }
        if (particleBucketMaskValid &&
            ReferenceEquals(__instance, lastScannedParticleManager) &&
            count == lastScannedParticleCount)
        {
            int qMask = BuildParticleQueryMask(inWater, inSub, blendState, background);
            if (qMask >= 0)
            {
                bool useVisible = lastScannedHasCamera &&
                    ReferenceEquals(Screen.Selected, GameMain.GameScreen) &&
                    GameMain.GameScreen?.Cam != null &&
                    GameMain.GameScreen.Cam.WorldView == lastScannedWorldView;
                int activeMask = useVisible ? particleVisibleBucketMask : particleBucketMask;
                if ((activeMask & qMask) == 0)
                {
                    SkippedEmptyParticleDraws++;
                    return false;
                }
            }
        }
        return true;
    }

    private static bool HasAnyVisibleWetHull(Rectangle worldView)
    {
        List<Hull> hulls = Hull.HullList;
        for (int i = 0; i < hulls.Count; i++)
        {
            Hull h = hulls[i];
            if (h == null || h.Removed || !HullUpdate(h)) { continue; }
            Rectangle r = h.Rect;
            if (h.Submarine != null)
            {
                Vector2 subPos = h.Submarine.DrawPosition;
                r = new Rectangle((int)(r.X + subPos.X), (int)(r.Y + subPos.Y), r.Width, r.Height);
            }
            if (!IsRectOutsideFrustumYUp(r, worldView, 64f))
            {
                return true;
            }
        }
        return false;
    }

    internal static WaterCopySkipMode TrySkipWaterCopyMode(GameScreen screen, GraphicsDevice graphics)
    {
        ParticleManager? pm = GameMain.ParticleManager;
        Camera? cam = screen.Cam;
        if (canSkipWaterCopyParticleDraw &&
            particleBucketMaskValid &&
            pm != null &&
            ReferenceEquals(pm, lastScannedParticleManager) &&
            PmParticleCount(pm) == lastScannedParticleCount &&
            lastScannedHasCamera &&
            cam != null &&
            cam.WorldView == lastScannedWorldView)
        {
            if ((particleVisibleBucketMask & WaterCopyNeededMask) == 0)
            {
                skipWaterCopyThisFrame = true;
                graphics.SamplerStates[0] = SamplerState.LinearClamp;
                SkippedWaterRtCopies++;
                return WaterCopySkipMode.SkipCopyAndAirParticles;
            }

            if (!hasWaterVisibleParticle &&
                WaterRenderer.BlurAmount <= 0.0f &&
                cam.Zoom >= 0.2f &&
                Hull.HullList.Count <= 2048 &&
                !HasAnyVisibleWetHull(cam.WorldView))
            {
                skipWaterCopyThisFrame = true;
                graphics.SamplerStates[0] = SamplerState.LinearClamp;
                SkippedWaterRtCopies++;
                return WaterCopySkipMode.SkipCopyOnly;
            }
        }
        skipWaterCopyThisFrame = false;
        return WaterCopySkipMode.None;
    }

    internal static RenderTarget2D GetWaterRenderTargetForDraw(GameScreen screen)
    {
        if (skipWaterCopyThisFrame)
        {
            skipWaterCopyThisFrame = false;
            return GsRenderTarget(screen);
        }
        return GsRenderTargetWater(screen);
    }

    internal static bool ShouldSkipDhdStructureDraw()
    {
        Func<bool>? isIdle = dhdIsDrawIdle;
        if (isIdle != null && isIdle())
        {
            SkippedDhdStructureDraws++;
            return true;
        }
        return false;
    }

    internal static bool ShouldSkipDhdStructureDrawPerInstance(Structure? structure)
    {
        Func<Structure?, bool>? isIdle = dhdIsStructureDrawIdle;
        if (isIdle != null && isIdle(structure))
        {
            SkippedDhdStructureDraws++;
            return true;
        }
        return false;
    }

    private static List<CodeInstruction> PrependVoidGuard(
        IEnumerable<CodeInstruction> instructions,
        ILGenerator il,
        MethodInfo? guardMethod,
        bool passArg0)
    {
        var list = new List<CodeInstruction>(instructions);
        if (guardMethod == null || list.Count == 0) { return list; }

        Label continueLabel = il.DefineLabel();
        var guard = new List<CodeInstruction>(passArg0 ? 4 : 3);
        if (passArg0)
        {
            guard.Add(new CodeInstruction(OpCodes.Ldarg_0));
        }
        guard.Add(new CodeInstruction(OpCodes.Call, guardMethod));
        guard.Add(new CodeInstruction(OpCodes.Brfalse, continueLabel));
        guard.Add(new CodeInstruction(OpCodes.Ret));

        guard[0].labels.AddRange(list[0].labels);
        list[0].labels.Clear();
        list[0].labels.Add(continueLabel);
        list.InsertRange(0, guard);
        return list;
    }

    private static IEnumerable<CodeInstruction> Transpile_Dhd_StructureDrawHook(IEnumerable<CodeInstruction> instructions, ILGenerator il)
    {
        MethodInfo? mSkip = typeof(ClientDrawMapAndHudCacheOpt).GetMethod(nameof(ShouldSkipDhdStructureDraw), AF, null, Type.EmptyTypes, null);
        return PrependVoidGuard(instructions, il, mSkip, passArg0: false);
    }

    private static IEnumerable<CodeInstruction> Transpile_Dhd_StructureDrawHookPerInstance(IEnumerable<CodeInstruction> instructions, ILGenerator il)
    {
        MethodInfo? mSkip = typeof(ClientDrawMapAndHudCacheOpt).GetMethod(nameof(ShouldSkipDhdStructureDrawPerInstance), AF, null, new[] { typeof(Structure) }, null);
        return PrependVoidGuard(instructions, il, mSkip, passArg0: true);
    }

    private static bool ClearDhdDrawShortCircuit()
    {
        dhdIsDrawIdle = null;
        dhdIsStructureDrawIdle = null;
        dhdBoundAssembly = null;
        return false;
    }

    private static bool TryBindDhdDrawShortCircuit()
    {
        Harmony? h = activeHarmony;
        MethodBase? mStructDraw = trackedStructureDraw;
        if (h == null || mStructDraw == null || !ThirdPartyModFingerprintGuard.Enabled)
        {
            return ClearDhdDrawShortCircuit();
        }

        Patches? info = Harmony.GetPatchInfo(mStructDraw);
        if (info == null)
        {
            return ClearDhdDrawShortCircuit();
        }

        MethodInfo? dhdPrefix = null;
        MethodInfo? dhdPostfix = null;

        for (int i = 0; i < info.Prefixes.Count; i++)
        {
            Patch p = info.Prefixes[i];
            if ((p.owner.StartsWith("directional.hull.deformation.", StringComparison.OrdinalIgnoreCase) ||
                 p.PatchMethod?.DeclaringType?.Name == "HullDeformationPatches") &&
                p.PatchMethod != null && p.PatchMethod.IsStatic && p.PatchMethod.ReturnType == typeof(void))
            {
                dhdPrefix = p.PatchMethod;
                break;
            }
        }
        for (int i = 0; i < info.Postfixes.Count; i++)
        {
            Patch p = info.Postfixes[i];
            if ((p.owner.StartsWith("directional.hull.deformation.", StringComparison.OrdinalIgnoreCase) ||
                 p.PatchMethod?.DeclaringType?.Name == "HullDeformationPatches") &&
                p.PatchMethod != null && p.PatchMethod.IsStatic && p.PatchMethod.ReturnType == typeof(void))
            {
                dhdPostfix = p.PatchMethod;
                break;
            }
        }

        if (dhdPrefix == null || dhdPostfix == null || dhdPrefix.DeclaringType != dhdPostfix.DeclaringType)
        {
            return ClearDhdDrawShortCircuit();
        }

        Type? patchesType = dhdPrefix.DeclaringType;
        Assembly? dhdAsm = patchesType?.Assembly;
        if (patchesType == null || dhdAsm == null)
        {
            return ClearDhdDrawShortCircuit();
        }

        if (dhdBoundAssembly != null &&
            dhdBoundAssembly.TryGetTarget(out Assembly? prevAsm) &&
            ReferenceEquals(prevAsm, dhdAsm) &&
            (dhdIsStructureDrawIdle != null || dhdIsDrawIdle != null))
        {
            return false;
        }

        bool okPrefix = ThirdPartyModFingerprintGuard.VerifyCSharpMethod("DHD::StructureDrawPrefix", dhdPrefix);
        bool okPostfix = ThirdPartyModFingerprintGuard.VerifyCSharpMethod("DHD::StructureDrawPostfix", dhdPostfix);
        if (!okPrefix || !okPostfix)
        {
            return ClearDhdDrawShortCircuit();
        }

        ClearDhdDrawShortCircuit();

        string ns = string.IsNullOrEmpty(patchesType.Namespace) ? "" : patchesType.Namespace + ".";
        Type? deformMgrType = dhdAsm.GetType(ns + "HullDeformationManager");
        Type? detachMgrType = dhdAsm.GetType(ns + "VisualWallDetachmentManager");
        if (deformMgrType == null || detachMgrType == null) { return false; }

        FieldInfo? fDrawCtx = patchesType.GetField("currentDrawContext", AF);
        FieldInfo? fStates = deformMgrType.GetField("States", AF);
        FieldInfo? fDetached = detachMgrType.GetField("Detached", AF);
        if (fDrawCtx == null || !fDrawCtx.IsStatic || fDrawCtx.FieldType.IsValueType ||
            fStates == null || !fStates.IsStatic || fStates.FieldType.IsValueType ||
            fDetached == null || !fDetached.IsStatic || fDetached.FieldType.IsValueType)
        {
            return false;
        }

        MethodInfo? mStatesCount = fStates.FieldType.GetProperty("Count")?.GetGetMethod();
        MethodInfo? mDetachedCount = fDetached.FieldType.GetProperty("Count")?.GetGetMethod();
        if (mStatesCount == null || mStatesCount.ReturnType != typeof(int) ||
            mDetachedCount == null || mDetachedCount.ReturnType != typeof(int))
        {
            return false;
        }

        MethodInfo? mStatesContains = fStates.FieldType.GetMethod("ContainsKey", new[] { typeof(Structure) });
        MethodInfo? mDetachedContains = fDetached.FieldType.GetMethod("ContainsKey", new[] { typeof(Structure) });
        ParameterInfo[] prePars = dhdPrefix.GetParameters();
        ParameterInfo[] postPars = dhdPostfix.GetParameters();
        bool canPerStructure =
            mStatesContains != null && mStatesContains.ReturnType == typeof(bool) &&
            mDetachedContains != null && mDetachedContains.ReturnType == typeof(bool) &&
            prePars.Length > 0 && prePars[0].ParameterType == typeof(Structure) &&
            postPars.Length > 0 && postPars[0].ParameterType == typeof(Structure);

        try
        {
            HarmonyMethod transpiler;
            if (canPerStructure)
            {
                var dm = new DynamicMethod(
                    "BaroTurbo_DhdIsStructureDrawIdle",
                    typeof(bool),
                    new[] { typeof(Structure) },
                    patchesType,
                    skipVisibility: true);
                ILGenerator il = dm.GetILGenerator();
                Label lblFalse = il.DefineLabel();
                Label lblTrue = il.DefineLabel();
                Label lblCheckDetached = il.DefineLabel();

                il.Emit(OpCodes.Ldsfld, fDrawCtx);
                il.Emit(OpCodes.Brtrue_S, lblFalse);

                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Brfalse_S, lblTrue);

                il.Emit(OpCodes.Ldsfld, fStates);
                il.Emit(OpCodes.Callvirt, mStatesCount);
                il.Emit(OpCodes.Brfalse_S, lblCheckDetached);

                il.Emit(OpCodes.Ldsfld, fStates);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Callvirt, mStatesContains!);
                il.Emit(OpCodes.Brtrue_S, lblFalse);

                il.MarkLabel(lblCheckDetached);
                il.Emit(OpCodes.Ldsfld, fDetached);
                il.Emit(OpCodes.Callvirt, mDetachedCount);
                il.Emit(OpCodes.Brfalse_S, lblTrue);

                il.Emit(OpCodes.Ldsfld, fDetached);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Callvirt, mDetachedContains!);
                il.Emit(OpCodes.Brtrue_S, lblFalse);

                il.MarkLabel(lblTrue);
                il.Emit(OpCodes.Ldc_I4_1);
                il.Emit(OpCodes.Ret);

                il.MarkLabel(lblFalse);
                il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Ret);

                dhdIsStructureDrawIdle = (Func<Structure?, bool>)dm.CreateDelegate(typeof(Func<Structure?, bool>));
                transpiler = new HarmonyMethod(typeof(ClientDrawMapAndHudCacheOpt), nameof(Transpile_Dhd_StructureDrawHookPerInstance));
            }
            else
            {
                var dm = new DynamicMethod(
                    "BaroTurbo_DhdIsDrawIdle",
                    typeof(bool),
                    Type.EmptyTypes,
                    patchesType,
                    skipVisibility: true);
                ILGenerator il = dm.GetILGenerator();
                Label lblFalse = il.DefineLabel();

                il.Emit(OpCodes.Ldsfld, fDrawCtx);
                il.Emit(OpCodes.Brtrue_S, lblFalse);

                il.Emit(OpCodes.Ldsfld, fStates);
                il.Emit(OpCodes.Callvirt, mStatesCount);
                il.Emit(OpCodes.Brtrue_S, lblFalse);

                il.Emit(OpCodes.Ldsfld, fDetached);
                il.Emit(OpCodes.Callvirt, mDetachedCount);
                il.Emit(OpCodes.Brtrue_S, lblFalse);

                il.Emit(OpCodes.Ldc_I4_1);
                il.Emit(OpCodes.Ret);

                il.MarkLabel(lblFalse);
                il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Ret);

                dhdIsDrawIdle = (Func<bool>)dm.CreateDelegate(typeof(Func<bool>));
                transpiler = new HarmonyMethod(typeof(ClientDrawMapAndHudCacheOpt), nameof(Transpile_Dhd_StructureDrawHook));
            }

            h.Patch(dhdPrefix, transpiler: transpiler);
            h.Patch(dhdPostfix, transpiler: transpiler);
            dhdBoundAssembly = new WeakReference<Assembly>(dhdAsm);
            return true;
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.LogWarning($"ClientDrawMapAndHudCacheOpt DHD draw short-circuit bind failed: {ex.Message}");
            return ClearDhdDrawShortCircuit();
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void InvalidateDeformParamCache()
    {
        lastDeformTex = null;
        lastDeformTintValid = false;
        lastDeformUvTLValid = false;
        lastDeformUvBRValid = false;
        lastDeformWasZero2x2 = false;
        lastDeformW = -1;
        lastDeformH = -1;
    }

    private static void ResetDeformSpriteCaches()
    {
        cachedDeformEffect = null;
        deformParamTex = null;
        deformParamTransform = null;
        deformParamTint = null;
        deformParamArray = null;
        deformParamW = null;
        deformParamH = null;
        deformParamUvTL = null;
        deformParamUvBR = null;
        lastDeformCam = null;
        lastDeformCamProjValid = false;
        InvalidateDeformParamCache();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsZero2x2DeformArray(Vector2[]? arr, int w, int h)
    {
        return w == 2 && h == 2 && arr != null && arr.Length == 4 &&
            arr[0] == Vector2.Zero && arr[1] == Vector2.Zero &&
            arr[2] == Vector2.Zero && arr[3] == Vector2.Zero;
    }

    private static bool Pre_DeformableSprite_Reset(bool __runOriginal, DeformableSprite __instance)
    {
        if (!__runOriginal || !canFastDeformReset || __instance == null) { return true; }
        if (!DsInitialized(__instance)) { DsInit(__instance); }

        ref Vector2[]? arr = ref DsDeformAmount(__instance);
        ref int w = ref DsDeformArrayWidth(__instance);
        ref int h = ref DsDeformArrayHeight(__instance);
        if (IsZero2x2DeformArray(arr, w, h))
        {
            return false;
        }

        w = 2;
        h = 2;
        if (arr == null || arr.Length != 4)
        {
            arr = new Vector2[4];
        }
        else
        {
            Array.Clear(arr, 0, 4);
        }
        return false;
    }

    private static bool Pre_DeformableSprite_Draw(
        bool __runOriginal,
        DeformableSprite __instance,
        Camera cam,
        Vector3 pos,
        Vector2 origin,
        float rotate,
        Vector2 scale,
        Color color,
        bool mirror,
        bool invert)
    {
        if (!__runOriginal || !canFastDeformDraw || __instance == null || cam == null)
        {
            InvalidateDeformParamCache();
            return true;
        }
        Sprite? sp = __instance.Sprite;
        if (sp == null || sp.Texture == null) { return false; }

        if (!DsInitialized(__instance)) { DsInit(__instance); }

        Rectangle srcRect = sp.SourceRect;
        if (srcRect.Location != DsSpritePos(__instance) || srcRect.Size != DsSpriteSize(__instance))
        {
            DsSetupVertexBuffers(__instance);
        }

        Effect? eff = DsEffect(null);
        if (eff == null)
        {
            InvalidateDeformParamCache();
            return true;
        }

        if (!ReferenceEquals(eff, cachedDeformEffect))
        {
            cachedDeformEffect = eff;
            EffectParameterCollection pars = eff.Parameters;
            deformParamTex = pars["xTexture"] ?? pars["TextureSampler+xTexture"];
            deformParamTransform = pars["xTransform"];
            deformParamTint = pars["tintColor"];
            deformParamArray = pars["deformArray"];
            deformParamW = pars["deformArrayWidth"];
            deformParamH = pars["deformArrayHeight"];
            deformParamUvTL = pars["uvTopLeft"];
            deformParamUvBR = pars["uvBottomRight"];
            InvalidateDeformParamCache();
        }

        if (deformParamTex == null || deformParamTransform == null || deformParamTint == null ||
            deformParamArray == null || deformParamW == null || deformParamH == null ||
            deformParamUvTL == null || deformParamUvBR == null)
        {
            return true;
        }

        Matrix camShader = cam.ShaderTransform;
        Point camRes = cam.Resolution;
        if (!lastDeformCamProjValid || !ReferenceEquals(cam, lastDeformCam) ||
            camRes != lastDeformCamResolution || camShader != lastDeformCamShaderTransform)
        {
            lastDeformCam = cam;
            lastDeformCamResolution = camRes;
            lastDeformCamShaderTransform = camShader;
            cachedDeformCamProj = camShader * Matrix.CreateOrthographic(camRes.X, camRes.Y, -1f, 1f) * 0.5f;
            lastDeformCamProjValid = true;
        }

        (float s, float c) = MathF.SinCos(-rotate);
        float m11 = scale.X * c;
        float m12 = scale.X * s;
        float m21 = scale.Y * s;
        float m22 = -scale.Y * c;
        float tx = -origin.X * scale.X;
        float ty = origin.Y * scale.Y;
        Matrix world = new Matrix(
            m11, m12, 0f, 0f,
            m21, m22, 0f, 0f,
            0f, 0f, 1f, 0f,
            tx * c - ty * s + pos.X, tx * s + ty * c + pos.Y, pos.Z, 1f);

        Texture2D tex = sp.Texture;
        if (!ReferenceEquals(tex, lastDeformTex))
        {
            deformParamTex.SetValue(tex);
            lastDeformTex = tex;
        }

        deformParamTransform.SetValue(world * cachedDeformCamProj);

        uint tintPacked = color.PackedValue;
        if (!lastDeformTintValid || tintPacked != lastDeformTintPacked)
        {
            deformParamTint.SetValue(color.ToVector4());
            lastDeformTintPacked = tintPacked;
            lastDeformTintValid = true;
        }

        Vector2[]? arr = DsDeformAmount(__instance);
        int w = DsDeformArrayWidth(__instance);
        int h = DsDeformArrayHeight(__instance);
        bool isZero2x2 = IsZero2x2DeformArray(arr, w, h);
        if (isZero2x2 && lastDeformWasZero2x2)
        {
            SkippedDeformArrayUploads++;
        }
        else
        {
            deformParamArray.SetValue(arr);
            if (w != lastDeformW)
            {
                deformParamW.SetValue(w);
                lastDeformW = w;
            }
            if (h != lastDeformH)
            {
                deformParamH.SetValue(h);
                lastDeformH = h;
            }
            lastDeformWasZero2x2 = isZero2x2;
        }

        if (invert) { mirror = !mirror; }
        Vector2 uvTL = mirror ? DsUvTopLeftFlipped(__instance) : DsUvTopLeft(__instance);
        if (!lastDeformUvTLValid || uvTL != lastDeformUvTL)
        {
            deformParamUvTL.SetValue(uvTL);
            lastDeformUvTL = uvTL;
            lastDeformUvTLValid = true;
        }
        Vector2 uvBR = mirror ? DsUvBottomRightFlipped(__instance) : DsUvBottomRight(__instance);
        if (!lastDeformUvBRValid || uvBR != lastDeformUvBR)
        {
            deformParamUvBR.SetValue(uvBR);
            lastDeformUvBR = uvBR;
            lastDeformUvBRValid = true;
        }

        GraphicsDevice gd = eff.GraphicsDevice;
        gd.SetVertexBuffer(mirror ? DsFlippedVertexBuffer(__instance) : DsVertexBuffer(__instance));
        gd.Indices = DsIndexBuffer(__instance);
        eff.CurrentTechnique.Passes[0].Apply();
        gd.DrawIndexedPrimitives(PrimitiveType.TriangleList, 0, 0, DsTriangleCount(__instance));
        FastDeformDraws++;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float ComputeSpriteConservativeRadius(Vector2 origin, Vector2 size, float maxScale)
    {
        float rx = Math.Max(Math.Abs(origin.X), Math.Abs(size.X - origin.X));
        float ry = Math.Max(Math.Abs(origin.Y), Math.Abs(size.Y - origin.Y));
        return MathF.Sqrt(rx * rx + ry * ry) * maxScale;
    }

    private static bool IsLevelObjectVisible(LevelObject lo, Vector2 camCenter, Rectangle worldView)
    {
        Vector3 pos = lo.Position;
        float dx = pos.X - camCenter.X;
        float dy = pos.Y - camCenter.Y;
        float parallax = pos.Z * LevelObjectManager.ParallaxStrength;
        Vector2 sc = lo.CurrentScale;
        float maxScale = Math.Max(Math.Abs(sc.X), Math.Abs(sc.Y));

        Sprite? sp = lo.Sprite;
        if (sp != null)
        {
            float radius = ComputeSpriteConservativeRadius(sp.Origin, sp.size, maxScale) + 32f;
            Vector2 spPos = new Vector2(pos.X - dx * parallax, pos.Y - dy * parallax);
            if (!IsPointOutsideFrustumYUp(spPos, worldView, radius))
            {
                return true;
            }
        }

        DeformableSprite? ds = lo.ActivePrefab?.DeformableSprite;
        if (ds != null)
        {
            float radius = ComputeSpriteConservativeRadius(ds.Origin, ds.Size, maxScale) * 1.5f + 128f;
            Vector2 dsPos = new Vector2(pos.X - dx * parallax, pos.Y + dy * parallax);
            if (!IsPointOutsideFrustumYUp(dsPos, worldView, radius))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsBackgroundCreatureVisible(BackgroundCreature bc, Camera cam, Rectangle worldView)
    {
        Vector2 drawPos = bc.GetDrawPosition(cam);
        float scale = Math.Abs(bc.GetScale());
        float maxRadius = 0f;

        Sprite? sp = bc.Prefab.Sprite;
        if (sp != null)
        {
            float r = ComputeSpriteConservativeRadius(sp.Origin, sp.size, scale) + 32f;
            if (r > maxRadius) { maxRadius = r; }
        }

        DeformableSprite? ds = bc.Prefab.DeformableSprite;
        if (ds != null)
        {
            float r = ComputeSpriteConservativeRadius(ds.Origin, ds.Size, scale) * 1.5f + 128f;
            if (r > maxRadius) { maxRadius = r; }
        }

        if (maxRadius <= 0f) { return false; }
        return !IsPointOutsideFrustumYUp(drawPos, worldView, maxRadius);
    }

    private static bool Pre_LevelObjectManager_DrawObjects(
        bool __runOriginal,
        LevelObjectManager __instance,
        SpriteBatch spriteBatch,
        Camera cam,
        BackgroundCreatureManager backgroundCreatureManager,
        List<ILevelRenderableObject> objectList)
    {
        if (!__runOriginal || !canFastLomDrawObjects || GameMain.DebugDraw || Level.Loaded == null) { return true; }
        List<LevelObject>[,]? grid = LomObjectGrid(__instance);
        if (grid == null || objectList == null) { return true; }

        const float gridSize = 2000f;
        Rectangle worldView = cam.WorldView;
        int gridW = grid.GetLength(0);
        int gridH = grid.GetLength(1);

        Rectangle indices = Rectangle.Empty;
        indices.X = (int)Math.Floor(worldView.X / gridSize);
        if (indices.X >= gridW) { return false; }
        indices.Y = (int)Math.Floor((worldView.Y - worldView.Height - Level.Loaded.BottomPos) / gridSize);
        if (indices.Y >= gridH) { return false; }
        indices.Width = (int)Math.Floor(worldView.Right / gridSize) + 1;
        if (indices.Width < 0) { return false; }
        indices.Height = (int)Math.Floor((worldView.Y - Level.Loaded.BottomPos) / gridSize) + 1;
        if (indices.Height < 0) { return false; }

        indices.X = Math.Max(indices.X, 0);
        indices.Y = Math.Max(indices.Y, 0);
        indices.Width = Math.Min(indices.Width, gridW - 1);
        indices.Height = Math.Min(indices.Height, gridH - 1);

        ref Rectangle curGridIndices = ref LomCurrentGridIndices(__instance);
        ref double nextRefresh = ref LomNextRefreshTime(__instance);
        if (__instance.ForceRefreshVisibleObjects || (curGridIndices != indices && Timing.TotalTime > nextRefresh))
        {
            LomRefreshVisibleObjects(__instance, indices, backgroundCreatureManager, cam.Zoom);
            __instance.ForceRefreshVisibleObjects = false;
            if (cam.Zoom < 0.1f)
            {
                nextRefresh = Timing.TotalTime + MathHelper.Lerp(1.0f, 0.0f, cam.Zoom * 10.0f);
            }
        }

        int objCount = objectList.Count;
        if (objCount == 0) { return false; }

        Vector2 camCenter = cam.WorldViewCenter;
        Color bgTexColor = Level.Loaded.BackgroundTextureColor;
        SamplerState samplerState =
            ReferenceEquals(objectList, LomVisibleObjectsMid(__instance)) ||
            ReferenceEquals(objectList, LomVisibleObjectsFront(__instance))
                ? SamplerState.LinearClamp
                : SamplerState.LinearWrap;
        bool batchOpen = true;
        bool batchHasSprites = true;
        float z = 0.0f;
        ClientStaticWallsOpt.Scenery? scenery = ClientStaticWallsOpt.KeepScenery(spriteBatch.GraphicsDevice, objectList, cam, bgTexColor);

        for (int idx = 0; idx < objCount; idx++)
        {
            if (scenery != null && scenery.IsNext(idx, out int kept))
            {
                if (batchOpen && batchHasSprites)
                {
                    spriteBatch.End();
                    batchOpen = false;
                    batchHasSprites = false;
                }

                scenery.DrawNext(cam, samplerState);
                idx += kept - 1;
                z += 0.0001f * kept;
                continue;
            }

            ILevelRenderableObject obj2 = objectList[idx];
            if (obj2 is LevelObject levelObject)
            {
                if (!IsLevelObjectVisible(levelObject, camCenter, worldView))
                {
                    CulledLevelObjects++;
                    z += 0.0001f;
                    continue;
                }

                Sprite? activeSprite = levelObject.Sprite;
                DeformableSprite? deformSprite = levelObject.ActivePrefab?.DeformableSprite;
                if (activeSprite != null)
                {
                    if (!batchOpen)
                    {
                        spriteBatch.Begin(SpriteSortMode.Deferred, BlendState.NonPremultiplied, samplerState, DepthStencilState.DepthRead, transformMatrix: cam.Transform);
                        batchOpen = true;
                        batchHasSprites = false;
                    }

                    ClientStaticWallsOpt.DrawPiece(spriteBatch, levelObject, camCenter, bgTexColor, z);
                    batchHasSprites = true;
                }

                if (deformSprite != null)
                {
                    if (batchOpen)
                    {
                        if (batchHasSprites)
                        {
                            spriteBatch.End();
                            batchOpen = false;
                            batchHasSprites = false;
                        }
                    }

                    if (levelObject.CurrentSpriteDeformation != null)
                    {
                        deformSprite.Deform(levelObject.CurrentSpriteDeformation);
                    }
                    else
                    {
                        deformSprite.Reset();
                    }

                    Vector3 pos = levelObject.Position;
                    Vector2 camDiff = new Vector2(pos.X, pos.Y) - camCenter;
                    camDiff.Y = -camDiff.Y;
                    float parallax = pos.Z * LevelObjectManager.ParallaxStrength;
                    Color spColor = levelObject.Prefab.SpriteColor;
                    deformSprite.Draw(
                        cam,
                        new Vector3(new Vector2(pos.X, pos.Y) - camDiff * parallax, z * 10.0f),
                        deformSprite.Origin,
                        levelObject.CurrentRotation,
                        levelObject.CurrentScale,
                        Color.Lerp(spColor, spColor.Multiply(bgTexColor), pos.Z / 5000.0f));
                }
            }
            else if (obj2 is BackgroundCreature backgroundCreature && cam.Zoom > 0.05f)
            {
                if (!IsBackgroundCreatureVisible(backgroundCreature, cam, worldView))
                {
                    CulledLevelObjects++;
                    z += 0.0001f;
                    continue;
                }

                bool hasDeform = backgroundCreature.Prefab.DeformableSprite != null;
                bool hasRegular = backgroundCreature.Prefab.Sprite != null;

                if (hasDeform && batchOpen && batchHasSprites)
                {
                    spriteBatch.End();
                    batchOpen = false;
                    batchHasSprites = false;
                }

                if (hasRegular && !batchOpen)
                {
                    spriteBatch.Begin(SpriteSortMode.Deferred, BlendState.NonPremultiplied, samplerState, DepthStencilState.DepthRead, transformMatrix: cam.Transform);
                    batchOpen = true;
                    batchHasSprites = false;
                }

                backgroundCreature.Draw(spriteBatch, cam);
                if (hasRegular) { batchHasSprites = true; }
            }

            z += 0.0001f;
        }

        if (!batchOpen)
        {
            spriteBatch.Begin(SpriteSortMode.Deferred, BlendState.NonPremultiplied, samplerState, DepthStencilState.DepthRead, transformMatrix: cam.Transform);
        }

        return false;
    }

    private static void Pre_Hull_UpdateVertices(Camera cam)
    {
        if (cam == null)
        {
            cachedHullWaterTransformValid = false;
            return;
        }
        cachedHullWaterTransform = cam.Transform * Matrix.CreateOrthographic(GameMain.GraphicsWidth, GameMain.GraphicsHeight, -1, 1) * 0.5f;
        cachedHullWaterTransformValid = true;
    }

    private static void Final_Hull_UpdateVertices()
    {
        cachedHullWaterTransformValid = false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Matrix GetCachedHullWaterTransform(Camera cam)
    {
        if (cachedHullWaterTransformValid)
        {
            return cachedHullWaterTransform;
        }
        return cam.Transform * Matrix.CreateOrthographic(GameMain.GraphicsWidth, GameMain.GraphicsHeight, -1, 1) * 0.5f;
    }

    private static IEnumerable<CodeInstruction> Transpile_Hull_UpdateVertices(IEnumerable<CodeInstruction> instructions)
    {
        var list = new List<CodeInstruction>(instructions);
        MethodInfo? mCamTransform = typeof(Camera).GetProperty(nameof(Camera.Transform), AF)?.GetGetMethod(true);
        MethodInfo? mCreateOrtho = typeof(Matrix).GetMethod(
            nameof(Matrix.CreateOrthographic),
            AF,
            null,
            new[] { typeof(float), typeof(float), typeof(float), typeof(float) },
            null);
        MethodInfo? mMatMulScalar = typeof(Matrix).GetMethod("op_Multiply", AF, null, new[] { typeof(Matrix), typeof(float) }, null);
        MethodInfo? mHelper = typeof(ClientDrawMapAndHudCacheOpt).GetMethod(nameof(GetCachedHullWaterTransform), AF);
        if (mCamTransform == null || mCreateOrtho == null || mMatMulScalar == null || mHelper == null) { return list; }

        for (int i = 0; i <= list.Count - 12; i++)
        {
            if (list[i].opcode == OpCodes.Ldarg_1 &&
                list[i + 1].Calls(mCamTransform) &&
                list[i + 8].Calls(mCreateOrtho) &&
                list[i + 11].Calls(mMatMulScalar))
            {
                var rep = new[]
                {
                    new CodeInstruction(OpCodes.Ldarg_1),
                    new CodeInstruction(OpCodes.Call, mHelper)
                };
                rep[0].labels.AddRange(list[i].labels);
                list.RemoveRange(i, 12);
                list.InsertRange(i, rep);
                hullUpdateVerticesTranspilerApplied = true;
                break;
            }
        }

        return list;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Matrix ComputeLightVolumeWorld(Vector2 offset, Vector2 translateVertices, Matrix transform)
    {
        float dx = offset.X + translateVertices.X;
        float dy = offset.Y + translateVertices.Y;
        transform.M41 += dx * transform.M11 + dy * transform.M21;
        transform.M42 += dx * transform.M12 + dy * transform.M22;
        transform.M43 += dx * transform.M13 + dy * transform.M23;
        transform.M44 += dx * transform.M14 + dy * transform.M24;
        return transform;
    }

    internal static void ApplyLightVolumeEffectFast(LightSource light, BasicEffect lightEffect, Vector2 offset, Matrix transform)
    {
        Matrix world = ComputeLightVolumeWorld(offset, LightTranslateVertices(light), transform);
        Vector3 diffuse = ComputeLightDiffuse(light);
        Texture2D? tex = ResolveLightVolumeTexture(light);

        bool changed = false;
        if (lightEffect.World != world)
        {
            lightEffect.World = world;
            changed = true;
        }
        if (lightEffect.DiffuseColor != diffuse)
        {
            lightEffect.DiffuseColor = diffuse;
            changed = true;
        }
        if (!ReferenceEquals(lightEffect.Texture, tex))
        {
            lightEffect.Texture = tex!;
            changed = true;
        }

        if (inContiguousLightVolumeLoop && lightEffectAppliedInLoop && !changed)
        {
            SkippedLightEffectApplies++;
            return;
        }

        lightEffect.CurrentTechnique.Passes[0].Apply();
        if (inContiguousLightVolumeLoop)
        {
            lightEffectAppliedInLoop = true;
        }
    }

    private static IEnumerable<CodeInstruction> Transpile_LightSource_DrawLightVolume(IEnumerable<CodeInstruction> instructions)
    {
        var list = new List<CodeInstruction>(instructions);
        FieldInfo? fPos = typeof(LightSource).GetField("position", AF);
        FieldInfo? fTranslate = typeof(LightSource).GetField("translateVertices", AF);
        MethodInfo? mCreateTrans = typeof(Matrix).GetMethod(nameof(Matrix.CreateTranslation), AF, null, new[] { typeof(Vector3) }, null);
        MethodInfo? mMatMul = typeof(Matrix).GetMethod("op_Multiply", AF, null, new[] { typeof(Matrix), typeof(Matrix) }, null);
        MethodInfo? mSetWorld = typeof(BasicEffect).GetProperty(nameof(BasicEffect.World), AF)?.GetSetMethod(true);
        MethodInfo? mPassApply = typeof(EffectPass).GetMethod(nameof(EffectPass.Apply), AF, null, Type.EmptyTypes, null);
        MethodInfo? mApplyFast = typeof(ClientDrawMapAndHudCacheOpt).GetMethod(nameof(ApplyLightVolumeEffectFast), AF);
        MethodInfo? mHelper = typeof(ClientDrawMapAndHudCacheOpt).GetMethod(nameof(ComputeLightVolumeWorld), AF);
        if (fPos == null || fTranslate == null || mCreateTrans == null || mMatMul == null || mSetWorld == null || mHelper == null)
        {
            return list;
        }

        for (int i = 1; i <= list.Count - 20; i++)
        {
            if (list[i].opcode == OpCodes.Ldarg_0 &&
                list[i + 1].opcode == OpCodes.Ldfld && Equals(list[i + 1].operand, fPos) &&
                list[i + 5].Calls(mCreateTrans) &&
                list[i + 11].opcode == OpCodes.Ldfld && Equals(list[i + 11].operand, fTranslate) &&
                list[i + 15].Calls(mCreateTrans) &&
                list[i + 16].Calls(mMatMul) &&
                list[i + 17].opcode == OpCodes.Ldarg_3 &&
                list[i + 18].Calls(mMatMul) &&
                list[i + 19].Calls(mSetWorld))
            {
                CodeInstruction ldOffset = new CodeInstruction(list[i + 8].opcode, list[i + 8].operand);

                int passApplyIdx = -1;
                if (mPassApply != null && mApplyFast != null && list[i - 1].opcode == OpCodes.Ldarg_2)
                {
                    int limit = Math.Min(list.Count, i + 95);
                    for (int k = i + 20; k < limit; k++)
                    {
                        if (list[k].Calls(mPassApply))
                        {
                            passApplyIdx = k;
                            break;
                        }
                    }
                }

                if (passApplyIdx > i + 20 && mApplyFast != null)
                {
                    int startIdx = i - 1;
                    var rep = new[]
                    {
                        new CodeInstruction(OpCodes.Ldarg_0),
                        new CodeInstruction(OpCodes.Ldarg_2),
                        ldOffset,
                        new CodeInstruction(OpCodes.Ldarg_3),
                        new CodeInstruction(OpCodes.Call, mApplyFast)
                    };
                    rep[0].labels.AddRange(list[startIdx].labels);
                    list.RemoveRange(startIdx, passApplyIdx - startIdx + 1);
                    list.InsertRange(startIdx, rep);
                    lightVolumeTranspilerApplied = true;
                    break;
                }

                var fallbackRep = new[]
                {
                    ldOffset,
                    new CodeInstruction(OpCodes.Ldarg_0),
                    new CodeInstruction(OpCodes.Ldfld, fTranslate),
                    new CodeInstruction(OpCodes.Ldarg_3),
                    new CodeInstruction(OpCodes.Call, mHelper)
                };
                fallbackRep[0].labels.AddRange(list[i].labels);
                list.RemoveRange(i, 19);
                list.InsertRange(i, fallbackRep);
                lightVolumeTranspilerApplied = true;
                break;
            }
        }

        return list;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Vector2 GetLightSourceOffsetFast(LightSourceParams p)
    {
        Vector2 offset = p.Offset;
        if (offset.X == 0f && offset.Y == 0f) { return Vector2.Zero; }
        float rad = p.RotationRad;
        if (rad == 0f) { return offset; }
        (float s, float c) = MathF.SinCos(rad);
        return new Vector2(offset.X * c - offset.Y * s, offset.X * s + offset.Y * c);
    }

    private static IEnumerable<CodeInstruction> Transpile_LightSource_DrawSprite(IEnumerable<CodeInstruction> instructions)
    {
        var list = new List<CodeInstruction>(instructions);
        MethodInfo? mGetOffset = typeof(LightSourceParams).GetMethod(nameof(LightSourceParams.GetOffset), AF, null, Type.EmptyTypes, null);
        MethodInfo? mGetOffsetFast = typeof(ClientDrawMapAndHudCacheOpt).GetMethod(nameof(GetLightSourceOffsetFast), AF);
        if (mGetOffset == null || mGetOffsetFast == null) { return list; }

        int edits = 0;
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i].Calls(mGetOffset))
            {
                list[i].opcode = OpCodes.Call;
                list[i].operand = mGetOffsetFast;
                edits++;
            }
        }
        LightSpriteDrawTranspilerApplied = edits >= 2;
        return list;
    }

    private static WallSubBufferChunks? BuildWallSubBufferChunks<T>(T[]? verts, Func<T, Vector3> getPos)
    {
        if (verts == null || verts.Length < 3) { return null; }
        int totalPrims = verts.Length / 3;
        int totalVerts = totalPrims * 3;
        int chunkCount = (totalVerts + WallChunkVertices - 1) / WallChunkVertices;
        var chunks = new WallChunkAabb[chunkCount];

        float bufMinX = float.PositiveInfinity;
        float bufMinY = float.PositiveInfinity;
        float bufMaxX = float.NegativeInfinity;
        float bufMaxY = float.NegativeInfinity;

        for (int c = 0; c < chunkCount; c++)
        {
            int startVert = c * WallChunkVertices;
            int endVert = Math.Min(startVert + WallChunkVertices, totalVerts);
            int primCount = (endVert - startVert) / 3;

            float minX = float.PositiveInfinity;
            float minY = float.PositiveInfinity;
            float maxX = float.NegativeInfinity;
            float maxY = float.NegativeInfinity;

            for (int v = startVert; v < endVert; v++)
            {
                Vector3 p = getPos(verts[v]);
                if (p.X < minX) { minX = p.X; }
                if (p.X > maxX) { maxX = p.X; }
                if (p.Y < minY) { minY = p.Y; }
                if (p.Y > maxY) { maxY = p.Y; }
            }

            chunks[c] = new WallChunkAabb(minX, minY, maxX, maxY, startVert, primCount);
            if (minX < bufMinX) { bufMinX = minX; }
            if (maxX > bufMaxX) { bufMaxX = maxX; }
            if (minY < bufMinY) { bufMinY = minY; }
            if (maxY > bufMaxY) { bufMaxY = maxY; }
        }

        return new WallSubBufferChunks
        {
            MinX = bufMinX,
            MinY = bufMinY,
            MaxX = bufMaxX,
            MaxY = bufMaxY,
            TotalPrims = totalPrims,
            Chunks = chunks
        };
    }

    private static WallBufferBounds GetOrBuildWallBufferBounds(LevelWallVertexBuffer vb)
    {
        var cache = wallBufferBoundsCache ??= new ConditionalWeakTable<LevelWallVertexBuffer, WallBufferBounds>();
        if (!cache.TryGetValue(vb, out WallBufferBounds? bounds))
        {
            bounds = new WallBufferBounds();
            cache.Add(vb, bounds);
        }

        VertexPositionColor[]? innerArr = WallVbInnerVertices(vb);
        VertexPositionColorTexture[]? wallArr = WallVbWallVertices(vb);
        VertexPositionColorTexture[]? edgeArr = WallVbEdgeVertices(vb);
        int innerLen = innerArr?.Length ?? 0;
        int wallLen = wallArr?.Length ?? 0;
        int edgeLen = edgeArr?.Length ?? 0;

        if (bounds.InnerLen != innerLen || bounds.WallLen != wallLen || bounds.EdgeLen != edgeLen)
        {
            bounds.Inner = BuildWallSubBufferChunks(innerArr, static v => v.Position);
            bounds.Wall = BuildWallSubBufferChunks(wallArr, static v => v.Position);
            bounds.Edge = BuildWallSubBufferChunks(edgeArr, static v => v.Position);
            bounds.InnerLen = innerLen;
            bounds.WallLen = wallLen;
            bounds.EdgeLen = edgeLen;

            float minX = float.PositiveInfinity;
            float minY = float.PositiveInfinity;
            float maxX = float.NegativeInfinity;
            float maxY = float.NegativeInfinity;
            ExpandBounds(bounds.Inner, ref minX, ref minY, ref maxX, ref maxY);
            ExpandBounds(bounds.Wall, ref minX, ref minY, ref maxX, ref maxY);
            ExpandBounds(bounds.Edge, ref minX, ref minY, ref maxX, ref maxY);

            bounds.MinX = minX;
            bounds.MinY = minY;
            bounds.MaxX = maxX;
            bounds.MaxY = maxY;
        }

        return bounds;

        static void ExpandBounds(WallSubBufferChunks? sub, ref float minX, ref float minY, ref float maxX, ref float maxY)
        {
            if (sub == null) { return; }
            if (sub.MinX < minX) { minX = sub.MinX; }
            if (sub.MaxX > maxX) { maxX = sub.MaxX; }
            if (sub.MinY < minY) { minY = sub.MinY; }
            if (sub.MaxY > maxY) { maxY = sub.MaxY; }
        }
    }

    private static void DrawCulledWallSubBuffer(
        GraphicsDevice graphicsDevice,
        BasicEffect effect,
        Texture2D? texture,
        VertexBuffer? gpuBuffer,
        WallSubBufferChunks? sub,
        float viewMinX,
        float viewMinY,
        float viewMaxX,
        float viewMaxY)
    {
        if (gpuBuffer == null || gpuBuffer.IsDisposed || sub == null || sub.TotalPrims <= 0) { return; }

        WallChunkAabb[] chunks = sub.Chunks;
        if (sub.MaxX < viewMinX || sub.MinX > viewMaxX || sub.MaxY < viewMinY || sub.MinY > viewMaxY)
        {
            CulledWallChunks += chunks.Length;
            return;
        }

        Span<int> runStarts = stackalloc int[MaxCoalescedWallRuns];
        Span<int> runPrims = stackalloc int[MaxCoalescedWallRuns];
        int runCount = 0;
        int visibleChunks = 0;
        int visiblePrims = 0;
        bool inRun = false;
        bool tooFragmented = false;

        for (int i = 0; i < chunks.Length; i++)
        {
            ref readonly WallChunkAabb ch = ref chunks[i];
            bool vis = ch.MaxX >= viewMinX && ch.MinX <= viewMaxX && ch.MaxY >= viewMinY && ch.MinY <= viewMaxY;
            if (!vis)
            {
                inRun = false;
                continue;
            }

            visibleChunks++;
            visiblePrims += ch.PrimCount;
            if (tooFragmented) { continue; }

            if (inRun)
            {
                runPrims[runCount - 1] += ch.PrimCount;
            }
            else if (runCount < MaxCoalescedWallRuns)
            {
                runStarts[runCount] = ch.StartVertex;
                runPrims[runCount] = ch.PrimCount;
                runCount++;
                inRun = true;
            }
            else
            {
                tooFragmented = true;
            }
        }

        if (visibleChunks == 0)
        {
            CulledWallChunks += chunks.Length;
            return;
        }

        if (texture != null && !ReferenceEquals(effect.Texture, texture))
        {
            effect.Texture = texture;
        }
        effect.CurrentTechnique.Passes[0].Apply();
        graphicsDevice.SetVertexBuffer(gpuBuffer);

        if (tooFragmented || visiblePrims * 4 >= sub.TotalPrims * 3)
        {
            graphicsDevice.DrawPrimitives(PrimitiveType.TriangleList, 0, sub.TotalPrims);
            return;
        }

        CulledWallChunks += chunks.Length - visibleChunks;
        for (int r = 0; r < runCount; r++)
        {
            graphicsDevice.DrawPrimitives(PrimitiveType.TriangleList, runStarts[r], runPrims[r]);
        }
    }

    private static bool IsLevelWallVisibleFast(
        LevelWall wall,
        Rectangle worldView,
        float viewSimLeft,
        float viewSimRight,
        float viewSimTop,
        float viewSimBottom)
    {
        Body? body = wall.Body;
        if (body == null || body.BodyType != BodyType.Static || staticWallAabbCache == null)
        {
            return wall.IsVisible(worldView);
        }

        List<Fixture> fixtures = body.FixtureList;
        int fixtureCount = fixtures.Count;
        Vector2 bodyPos = body.Position;
        float bodyRot = body.Rotation;
        CachedWallAabb cache = staticWallAabbCache.GetOrCreateValue(wall);
        if (cache.FixtureCount != fixtureCount || cache.BodyPos != bodyPos || cache.BodyRot != bodyRot)
        {
            if (fixtureCount == 0)
            {
                cache.Empty = true;
            }
            else
            {
                float minX = float.MaxValue;
                float minY = float.MaxValue;
                float maxX = float.MinValue;
                float maxY = float.MinValue;
                for (int i = 0; i < fixtureCount; i++)
                {
                    fixtures[i].GetAABB(out AABB aabb, 0);
                    float lx = aabb.LowerBound.X + bodyPos.X;
                    float ly = aabb.LowerBound.Y + bodyPos.Y;
                    float ux = aabb.UpperBound.X + bodyPos.X;
                    float uy = aabb.UpperBound.Y + bodyPos.Y;
                    if (lx < minX) { minX = lx; }
                    if (ly < minY) { minY = ly; }
                    if (ux > maxX) { maxX = ux; }
                    if (uy > maxY) { maxY = uy; }
                }
                cache.Empty = false;
                cache.MinX = minX;
                cache.MinY = minY;
                cache.MaxX = maxX;
                cache.MaxY = maxY;
            }
            cache.BodyPos = bodyPos;
            cache.BodyRot = bodyRot;
            cache.FixtureCount = fixtureCount;
        }

        if (cache.Empty) { return false; }
        return !(cache.MinX > viewSimRight || cache.MinY > viewSimTop || cache.MaxX < viewSimLeft || cache.MaxY < viewSimBottom);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ComputeCameraViewBounds(
        Camera cam,
        out float viewMinX,
        out float viewMaxX,
        out float viewMinY,
        out float viewMaxY)
    {
        Rectangle worldView = cam.WorldView;
        if (cam.Rotation == 0f)
        {
            viewMinX = worldView.X;
            viewMaxX = worldView.X + worldView.Width;
            viewMinY = worldView.Y - worldView.Height;
            viewMaxY = worldView.Y;
        }
        else
        {
            Vector2 center = cam.WorldViewCenter;
            float halfDiag = 0.5f * MathF.Sqrt((float)worldView.Width * worldView.Width + (float)worldView.Height * worldView.Height);
            viewMinX = center.X - halfDiag;
            viewMaxX = center.X + halfDiag;
            viewMinY = center.Y - halfDiag;
            viewMaxY = center.Y + halfDiag;
        }
    }

    private static bool Pre_LevelRenderer_RenderWalls(bool __runOriginal, LevelRenderer __instance, GraphicsDevice graphicsDevice, Camera cam)
    {
        if (!__runOriginal || !canFastRenderWalls || __instance == null || graphicsDevice == null || cam == null)
        {
            return true;
        }

        List<LevelWallVertexBuffer> vertexBuffers = LrVertexBuffers(__instance);
        if (vertexBuffers.Count == 0) { return false; }

        Level level = LrLevel(__instance);
        BasicEffect wallCenterEffect = LrWallCenterEffect(null);
        BasicEffect wallEdgeEffect = LrWallEdgeEffect(null);
        BasicEffect wallInnerEffect = LrWallInnerEffect(null);
        if (level == null || wallCenterEffect == null || wallEdgeEffect == null || wallInnerEffect == null)
        {
            return true;
        }

        RasterizerState defaultRasterizerState = graphicsDevice.RasterizerState;
        Matrix transformMatrix = cam.ShaderTransform
            * Matrix.CreateOrthographic(GameMain.GraphicsWidth, GameMain.GraphicsHeight, -1, 100) * 0.5f;

        graphicsDevice.SamplerStates[0] = SamplerState.LinearWrap;
        graphicsDevice.RasterizerState = LrCullNone(__instance);

        Rectangle worldView = cam.WorldView;
        Vector2 viewLocSim = ConvertUnits.ToSimUnits(new Vector2(worldView.X, worldView.Y));
        Vector2 viewSizeSim = ConvertUnits.ToSimUnits(new Vector2(worldView.Width, worldView.Height));
        float viewSimLeft = viewLocSim.X;
        float viewSimRight = viewLocSim.X + viewSizeSim.X;
        float viewSimTop = viewLocSim.Y;
        float viewSimBottom = viewLocSim.Y - viewSizeSim.Y;
        LevelGenerationParams genParams = level.GenerationParams;

        for (int pass = 0; pass < 2; pass++)
        {
            List<LevelWall>? wallList = pass == 0 ? level.ExtraWalls : level.UnsyncedExtraWalls;
            if (wallList == null) { continue; }
            for (int w = 0; w < wallList.Count; w++)
            {
                LevelWall wall = wallList[w];
                if (wall is not DestructibleLevelWall destructibleWall || destructibleWall.Destroyed) { continue; }
                if (!IsLevelWallVisibleFast(wall, worldView, viewSimLeft, viewSimRight, viewSimTop, viewSimBottom)) { continue; }

                Matrix wallTransform = wall.GetTransform() * transformMatrix;
                wallCenterEffect.Texture = genParams.DestructibleWallSprite?.Texture ?? genParams.WallSprite.Texture;
                wallCenterEffect.World = wallTransform;
                wallCenterEffect.Alpha = wall.Alpha;
                wallCenterEffect.CurrentTechnique.Passes[0].Apply();
                graphicsDevice.SetVertexBuffer(wall.WallBuffer);
                graphicsDevice.DrawPrimitives(PrimitiveType.TriangleList, 0, wall.WallBuffer.VertexCount / 3);

                if (destructibleWall.Damage > 0.0f)
                {
                    wallCenterEffect.Texture = genParams.WallSpriteDestroyed.Texture;
                    wallCenterEffect.Alpha = MathHelper.Lerp(0.2f, 1.0f, destructibleWall.Damage / destructibleWall.MaxHealth) * wall.Alpha;
                    wallCenterEffect.CurrentTechnique.Passes[0].Apply();
                    graphicsDevice.DrawPrimitives(PrimitiveType.TriangleList, 0, wall.WallEdgeBuffer.VertexCount / 3);
                }

                wallEdgeEffect.Texture = genParams.DestructibleWallEdgeSprite?.Texture ?? genParams.WallEdgeSprite.Texture;
                wallEdgeEffect.World = wallTransform;
                wallEdgeEffect.Alpha = wall.Alpha;
                wallEdgeEffect.CurrentTechnique.Passes[0].Apply();
                graphicsDevice.SetVertexBuffer(wall.WallEdgeBuffer);
                graphicsDevice.DrawPrimitives(PrimitiveType.TriangleList, 0, wall.WallEdgeBuffer.VertexCount / 3);
            }
        }

        wallEdgeEffect.Alpha = wallInnerEffect.Alpha = wallCenterEffect.Alpha = 1.0f;
        wallCenterEffect.World = wallInnerEffect.World = wallEdgeEffect.World = transformMatrix;

        const float CullMargin = 64f;
        ComputeCameraViewBounds(cam, out float viewMinX, out float viewMaxX, out float viewMinY, out float viewMaxY);
        viewMinX -= CullMargin;
        viewMaxX += CullMargin;
        viewMinY -= CullMargin;
        viewMaxY += CullMargin;

        for (int b = 0; b < vertexBuffers.Count; b++)
        {
            LevelWallVertexBuffer vb = vertexBuffers[b];
            if (vb == null || vb.IsDisposed) { continue; }
            WallBufferBounds bounds = GetOrBuildWallBufferBounds(vb);
            if (bounds.MaxX < viewMinX || bounds.MinX > viewMaxX || bounds.MaxY < viewMinY || bounds.MinY > viewMaxY)
            {
                CulledWallBuffers++;
                continue;
            }

            DrawCulledWallSubBuffer(graphicsDevice, wallInnerEffect, null, vb.WallInnerBuffer, bounds.Inner, viewMinX, viewMinY, viewMaxX, viewMaxY);
            DrawCulledWallSubBuffer(graphicsDevice, wallCenterEffect, vb.WallTexture, vb.WallBuffer, bounds.Wall, viewMinX, viewMinY, viewMaxX, viewMaxY);
            DrawCulledWallSubBuffer(graphicsDevice, wallEdgeEffect, vb.EdgeTexture, vb.WallEdgeBuffer, bounds.Edge, viewMinX, viewMinY, viewMaxX, viewMaxY);
        }

        wallCenterEffect.Texture = genParams.WallSprite.Texture;
        wallEdgeEffect.Texture = genParams.WallEdgeSprite.Texture;

        for (int pass = 0; pass < 2; pass++)
        {
            List<LevelWall>? wallList = pass == 0 ? level.ExtraWalls : level.UnsyncedExtraWalls;
            if (wallList == null) { continue; }
            for (int w = 0; w < wallList.Count; w++)
            {
                LevelWall wall = wallList[w];
                if (wall is DestructibleLevelWall) { continue; }
                if (!IsLevelWallVisibleFast(wall, worldView, viewSimLeft, viewSimRight, viewSimTop, viewSimBottom)) { continue; }

                Matrix wallTransform = wall.GetTransform() * transformMatrix;
                wallCenterEffect.World = wallTransform;
                wallCenterEffect.Alpha = wall.Alpha;
                wallCenterEffect.CurrentTechnique.Passes[0].Apply();
                graphicsDevice.SetVertexBuffer(wall.WallBuffer);
                graphicsDevice.DrawPrimitives(PrimitiveType.TriangleList, 0, wall.WallBuffer.VertexCount / 3);

                wallEdgeEffect.World = wallTransform;
                wallEdgeEffect.Alpha = wall.Alpha;
                wallEdgeEffect.CurrentTechnique.Passes[0].Apply();
                graphicsDevice.SetVertexBuffer(wall.WallEdgeBuffer);
                graphicsDevice.DrawPrimitives(PrimitiveType.TriangleList, 0, wall.WallEdgeBuffer.VertexCount / 3);
            }
        }

        graphicsDevice.RasterizerState = defaultRasterizerState;
        return false;
    }

    private static bool Pre_GameScreen_Draw(bool __runOriginal, GameScreen __instance, GraphicsDevice graphics, SpriteBatch spriteBatch)
    {
        if (!dhdProbedThisRound)
        {
            dhdProbedThisRound = true;
            TryBindDhdDrawShortCircuit();
        }
        charVisUpdatedThisFrame = false;
        hudPreparedForFrame = false;
        hudDecisionHandledInGameScreen = true;

        if (!__runOriginal) { RecordHudBypass(HudBypassReason.PrevPrefixSkip); return true; }
        if (!hudCacheEnabled) { RecordHudBypass(HudBypassReason.Disabled); return true; }
        if (!canFastGuiDraw) { RecordHudBypass(HudBypassReason.ExtPatch); return true; }
        if (incompatibleHudModDetected) { RecordHudBypass(HudBypassReason.IncompatMod); return true; }
        if (__instance == null || graphics == null || graphics.IsDisposed || spriteBatch == null)
        {
            RecordHudBypass(HudBypassReason.NullGraphics);
            return true;
        }

        MouseState ms = playerInputGetMouseState != null ? playerInputGetMouseState() : default;
        MouseState oldMs = playerInputGetOldMouseState != null ? playerInputGetOldMouseState() : default;
        KeyboardState ks = PlayerInput.GetKeyboardState;
        bool anyKeyDown = ks != default;
        int kbHash = ks.GetHashCode();
        bool anyMouseDown = ms.LeftButton == ButtonState.Pressed
            || ms.RightButton == ButtonState.Pressed
            || ms.MiddleButton == ButtonState.Pressed
            || ms.XButton1 == ButtonState.Pressed
            || ms.XButton2 == ButtonState.Pressed
            || (oldMs.LeftButton == ButtonState.Pressed && ms.LeftButton == ButtonState.Released)
            || (oldMs.RightButton == ButtonState.Pressed && ms.RightButton == ButtonState.Released)
            || (oldMs.MiddleButton == ButtonState.Pressed && ms.MiddleButton == ButtonState.Released);

        int vpW = GameMain.GraphicsWidth;
        int vpH = GameMain.GraphicsHeight;
        SurfaceFormat bbFormat = graphics.PresentationParameters.BackBufferFormat;
        bool showFps = GameMain.ShowFPS;
        int roundedFps = showFps && GameMain.PerformanceCounter != null
            ? (int)Math.Round(GameMain.PerformanceCounter.AverageFramesPerSecond)
            : 0;

        bool activeDrag = GUIScrollBar.DraggingBar != null
            || Inventory.DraggingItems.Count > 0
            || MapEntity.Resizing
            || MapEntity.StartMovingPos != Vector2.Zero
            || (GameMain.GameSession?.CrewManager?.DragOrder ?? false);

        var decisionInput = new HudCacheDecisionInput
        {
            Enabled = hudCacheEnabled,
            PatchSafe = canFastGuiDraw,
            IncompatibleModDetected = incompatibleHudModDetected,
            IsGameScreen = Screen.Selected != null && ReferenceEquals(Screen.Selected, GameMain.GameScreen),
            IsPaused = GameMain.Instance == null || GameMain.Instance.Paused,
            DisableHud = GUI.DisableHUD,
            InputBlockingMenuOpen = GUI.InputBlockingMenuOpen,
            ScreenChanged = GUI.ScreenChanged,
            HasModalMessageBox = HasModalMessageBox(),
            ShowPerfOrDebug = GameMain.ShowPerf || GameMain.DebugDraw || GameMain.GCHelperOverlay || HUDLayoutSettings.DebugDraw,
            HasWorldMessages = HasWorldMessages(),
            IsSavingIndicatorVisible = guiGetSavingIndicatorAlpha != null && guiGetSavingIndicatorAlpha() > 0,
            HasSpecialBlendItemHud = HasActiveSpecialBlendItemHud(Character.Controlled),
            HealthWindowOpen = CharacterHealth.OpenHealthWindow != null,
            BackbufferBound = graphics.RenderTargetCount == 0,
            HasValidRt = hudCacheRt != null && !hudCacheRt.IsDisposed && hudCacheRt.Width == vpW && hudCacheRt.Height == vpH && hudCacheRt.Format == bbFormat,
            ViewportWidth = vpW,
            ViewportHeight = vpH,
            BackbufferFormat = bbFormat,
            SimTickEpoch = simTickEpoch,
            MouseX = ms.X,
            MouseY = ms.Y,
            AnyMouseButtonDown = anyMouseDown,
            ScrollWheel = ms.ScrollWheelValue,
            HorizontalScrollWheel = ms.HorizontalScrollWheelValue,
            AnyKeyboardKeyDown = anyKeyDown,
            KeyboardStateHash = kbHash,
            MouseOn = GUI.MouseOn,
            HasKeyboardSubscriber = GUI.KeyboardDispatcher?.Subscriber != null,
            ActiveDragOrResize = activeDrag,
            UiScale = Inventory.UIScale,
            HudScale = GUI.Scale,
            ShowFps = showFps,
            RoundedFps = roundedFps,
            ScreenOverlayColor = GUI.ScreenOverlayColor,
            ExplicitDirty = hudCacheExplicitDirty
        };

        HudCacheAction action = EvaluateHudCacheDecision(in decisionInput, ref hudCacheSnapshot, out HudBypassReason bypassReason);
        if (action == HudCacheAction.Bypass)
        {
            RecordHudBypass(bypassReason);
            if (hudCacheRt != null && (vpW <= 0 || vpH <= 0 || hudCacheRt.Width != vpW || hudCacheRt.Height != vpH || hudCacheRt.Format != bbFormat))
            {
                DisposeHudCacheRt();
            }
            return true;
        }

        if (action == HudCacheAction.RenderAndComposite)
        {
            if (hudCacheRt == null || hudCacheRt.IsDisposed || hudCacheRt.Width != vpW || hudCacheRt.Height != vpH || hudCacheRt.Format != bbFormat)
            {
                ReleaseHudCacheRt();
                try
                {
                    hudCacheRt = new RenderTarget2D(graphics, vpW, vpH, false, bbFormat, DepthFormat.None, 0, RenderTargetUsage.PreserveContents);
                }
                catch
                {
                    hudCacheSnapshot.Valid = false;
                    hudCacheSnapshot.MouseOn = null;
                    RecordHudBypass(HudBypassReason.RtAllocFail);
                    return true;
                }
            }

            HudCacheMisses++;
            hudCacheExplicitDirty = false;

            Rectangle prevScissor = graphics.ScissorRectangle;
            bool savedHideCursor = GUI.HideCursor;
            bool renderSucceeded = false;
            long refreshStartTicks = Stopwatch.GetTimestamp();

            try
            {
                graphics.SetRenderTarget(hudCacheRt);
                graphics.ScissorRectangle = new Rectangle(0, 0, vpW, vpH);
                graphics.Clear(Color.Transparent);

                // Barotrauma's default BlendState.NonPremultiplied uses ColorSrc=SrcAlpha, ColorDst=InvSrcAlpha,
                // AlphaSrc=One, AlphaDst=InvSrcAlpha, which produces exact premultiplied RGB + Porter-Duff alpha in hudCacheRt.
                spriteBatch.Begin(SpriteSortMode.Deferred, BlendState.NonPremultiplied, GUI.SamplerState, null, GameMain.ScissorTestEnable);
                GUI.HideCursor = true;
                isRenderingHudCache = true;
                Action<Camera, SpriteBatch>? origGuiDraw = callOriginalGuiDraw;
                if (origGuiDraw != null)
                {
                    origGuiDraw(__instance.Cam, spriteBatch);
                }
                else
                {
                    GUI.Draw(__instance.Cam, spriteBatch);
                }
                spriteBatch.End();
                renderSucceeded = true;
            }
            finally
            {
                HudCacheRefreshTicks += Stopwatch.GetTimestamp() - refreshStartTicks;
                HudCacheRefreshCalls++;
                isRenderingHudCache = false;
                GUI.HideCursor = savedHideCursor;
                if (!renderSucceeded)
                {
                    hudCacheSnapshot.Valid = false;
                }
                // Runs before DrawMap touches the backbuffer so MonoGame's DiscardContents clear never wipes the rendered world.
                graphics.SetRenderTarget(null);
                graphics.ScissorRectangle = prevScissor;
            }

            if (renderSucceeded)
            {
                hudPreparedForFrame = true;
                hudPreparedWidth = vpW;
                hudPreparedHeight = vpH;
            }
            return true;
        }

        HudCacheHits++;
        hudPreparedForFrame = true;
        hudPreparedWidth = vpW;
        hudPreparedHeight = vpH;
        return true;
    }

    private static void Post_GameScreen_Draw()
    {
        charVisUpdatedThisFrame = false;
        hudPreparedForFrame = false;
        hudDecisionHandledInGameScreen = false;
        skipWaterCopyThisFrame = false;
        particleBucketMaskValid = false;
    }

    private static bool Pre_GUI_Draw(bool __runOriginal, Camera cam, SpriteBatch spriteBatch)
    {
        if (isRenderingHudCache) { return true; }
        if (!hudPreparedForFrame)
        {
            if (!hudDecisionHandledInGameScreen)
            {
                if (!__runOriginal) { RecordHudBypass(HudBypassReason.PrevPrefixSkip); }
                else if (!hudCacheEnabled) { RecordHudBypass(HudBypassReason.Disabled); }
                else if (!canFastGuiDraw) { RecordHudBypass(HudBypassReason.ExtPatch); }
                else if (incompatibleHudModDetected) { RecordHudBypass(HudBypassReason.IncompatMod); }
                else { RecordHudBypass(HudBypassReason.NotGameScreen); }
            }
            return true;
        }

        hudPreparedForFrame = false;

        if (!__runOriginal) { RecordHudBypass(HudBypassReason.PrevPrefixSkip); return true; }
        if (spriteBatch == null || hudCacheRt == null || hudCacheRt.IsDisposed) { RecordHudBypass(HudBypassReason.NullGraphics); return true; }
        if (Screen.Selected == null || !ReferenceEquals(Screen.Selected, GameMain.GameScreen)) { RecordHudBypass(HudBypassReason.NotGameScreen); return true; }

        guiClearUsedIndicatorAngles?.Invoke();

        // Flush any preceding live world-space HUD draws (Character.DrawHUD, GameSession.Draw, DrawGUIMessages)
        // onto the backbuffer, then composite the prepared screen-space HUD RT without switching render targets.
        spriteBatch.End();

        hudCompositeBlendState ??= CreatePremultipliedOverBlendState();
        spriteBatch.Begin(SpriteSortMode.Deferred, hudCompositeBlendState, SamplerState.PointClamp, DepthStencilState.None, RasterizerState.CullNone);
        spriteBatch.Draw(hudCacheRt, new Rectangle(0, 0, hudPreparedWidth, hudPreparedHeight), Color.White);
        spriteBatch.End();

        spriteBatch.Begin(SpriteSortMode.Deferred, null, GUI.SamplerState, null, GameMain.ScissorTestEnable);
        guiDrawCursor?.Invoke(spriteBatch);
        GUI.HideCursor = false;

        return false;
    }
}
#endif
