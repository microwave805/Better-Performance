using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Text.Unicode;
using System.Threading;
using Barotrauma;
using Barotrauma.Items.Components;
using HarmonyLib;
using Microsoft.Xna.Framework;
#if CLIENT
using System.Collections.Immutable;
using Barotrauma.Extensions;
using Barotrauma.Lights;
using Barotrauma.SpriteDeformations;
using FarseerPhysics.Dynamics;
using Microsoft.Xna.Framework.Graphics;
#endif

namespace BaroTurbo;

internal sealed class ClientDrawCoreOpt : ITurboModule
{
    private const BindingFlags AF = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

    private static byte[]? charCategoryBlockLut;
    private static MethodBase? trackedGetSpecialCats;
    private static bool canFastTextCategories;

    internal static long FastTextCategoryHits;
    internal static long FastTextAsciiExits;

#if CLIENT
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "mutex")]
    private static extern ref object PerfMutex(PerformanceCounter pc);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "elapsedTicks")]
    private static extern ref Dictionary<string, Queue<long>> PerfElapsedTicks(PerformanceCounter pc);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "avgTicksPerFrame")]
    private static extern ref Dictionary<string, long> PerfAvgTicks(PerformanceCounter pc);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "hudInfoHeight")]
    private static extern ref float CharHudInfoHeight(Character c);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "hudInfoVisible")]
    private static extern ref bool CharHudInfoVisible(Character c);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "info")]
    private static extern ref CharacterInfo? CharInfoField(Character c);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "textlessSpeechBubble")]
    private static extern ref SpeechBubble? CharTextlessSpeechBubble(Character c);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "debugInteractablesAtCursor")]
    private static extern ref List<Item> CharDebugAtCursor(Character c);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "debugInteractablesInRange")]
    private static extern ref List<Item> CharDebugInRange(Character c);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "debugInteractablesNearCursor")]
    private static extern ref List<(Item item, float dist)> CharDebugNearCursor(Character c);

    [UnsafeAccessor(UnsafeAccessorKind.StaticField, Name = "highlightedEntities")]
    private static extern ref HashSet<MapEntity> MapEntityHighlightedEntities(MapEntity? _);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "overlayColor")]
    private static extern ref Color CampaignOverlayColor(CampaignMode cm);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "overlaySprite")]
    private static extern ref Sprite? CampaignOverlaySprite(CampaignMode cm);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "endRoundButton")]
    private static extern ref GUIButton CampaignEndRoundButton(CampaignMode cm);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "prevCampaignUIAutoOpenType")]
    private static extern ref CampaignMode.TransitionType CampaignPrevAutoOpen(CampaignMode cm);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "styleHierarchy")]
    private static extern ref Identifier[]? CompStyleHierarchy(GUIComponent c);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_previousState")]
    private static extern ref GUIComponent.ComponentState CompPreviousState(GUIComponent c);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_currentColor")]
    private static extern ref Color CompCurrentColor(GUIComponent c);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "spriteFadeTimer")]
    private static extern ref float CompSpriteFadeTimer(GUIComponent c);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "flashColor")]
    private static extern ref Color CompFlashColor(GUIComponent c);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "flashDuration")]
    private static extern ref float CompFlashDuration(GUIComponent c);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "flashTimer")]
    private static extern ref float CompFlashTimer(GUIComponent c);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "flashRectInflate")]
    private static extern ref Vector2 CompFlashRectInflate(GUIComponent c);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "useRectangleFlash")]
    private static extern ref bool CompUseRectFlash(GUIComponent c);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "useCircularFlash")]
    private static extern ref bool CompUseCircFlash(GUIComponent c);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "GetColor")]
    private static extern Color CompGetColor(GUIComponent c, GUIComponent.ComponentState state);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "GetBlendedColor")]
    private static extern Color CompGetBlendedColor(GUIComponent c, Color targetColor, ref Color blendedColor);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "scaleToFit")]
    private static extern ref GUIImage.ScalingMode GuiImageScaleToFit(GUIImage img);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "topMostOverrideFile")]
    private static extern ref ContentFile? ComponentStylesTopOverride(PrefabCollection<GUIComponentStyle> col);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "frame")]
    private static extern ref GUIFrame PbFrame(GUIProgressBar pb);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "slider")]
    private static extern ref GUIFrame PbSlider(GUIProgressBar pb);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "barSize")]
    private static extern ref float PbBarSize(GUIProgressBar pb);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "showFrame")]
    private static extern ref bool PbShowFrame(GUIProgressBar pb);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "children")]
    private static extern ref List<RectTransform> RectTransformChildren(RectTransform rt);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "draggedElement")]
    private static extern ref GUIComponent? ListBoxDraggedElement(GUIListBox lb);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "currentDragMode")]
    private static extern ref GUIListBox.DragMode ListBoxDragMode(GUIListBox lb);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "CalculateChildrenOffsets")]
    private static extern void ListBoxCalcOffsets(GUIListBox lb, Action<int, Point> callback);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "size")]
    private static extern ref uint FontSizeField(ScalableFont f);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "baseHeight")]
    private static extern ref int FontBaseHeight(ScalableFont f);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "texCoords")]
    private static extern ref Dictionary<uint, ScalableFont.GlyphData> FontTexCoords(ScalableFont f);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "textures")]
    private static extern ref List<Texture2D> FontTextures(ScalableFont f);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "graphicsDevice")]
    private static extern ref GraphicsDevice? FontGraphicsDevice(ScalableFont f);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "iconFont")]
    private static extern ref ScalableFont? FontIconFont(ScalableFont f);

    [UnsafeAccessor(UnsafeAccessorKind.StaticField, Name = "quadVertices")]
    private static extern ref VertexPositionColorTexture[] FontQuadVertices(ScalableFont? _);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "DynamicRenderAtlas")]
    private static extern void FontDynamicRenderAtlasStr(ScalableFont f, GraphicsDevice gd, string str);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "character")]
    private static extern ref Character RagdollCharacter(Ragdoll r);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "character")]
    private static extern ref Character LimbCharacter(Limb l);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "tintEffectParams")]
    private static extern ref SpriteBatch.EffectWithParams LimbTintEffectParams(Limb l);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "allowedSlots")]
    private static extern ref HashSet<InvSlotType> ItemAllowedSlots(Item item);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "items")]
    private static extern ref List<Item> ItemSlotItems(Inventory.ItemSlot slot);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "slots")]
    private static extern ref Inventory.ItemSlot[] InvSlots(Inventory inv);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "prevUIScale")]
    private static extern ref float InvPrevUIScale(Inventory inv);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "prevHUDScale")]
    private static extern ref float InvPrevHUDScale(Inventory inv);

    [UnsafeAccessor(UnsafeAccessorKind.StaticField, Name = "highlightedSubInventorySlots")]
    private static extern ref HashSet<Inventory.SlotReference> InvHighlightedSubSlots(Inventory? _);

    [UnsafeAccessor(UnsafeAccessorKind.StaticField, Name = "selectedSlot")]
    private static extern ref Inventory.SlotReference? InvSelectedSlot(Inventory? _);

    [UnsafeAccessor(UnsafeAccessorKind.StaticField, Name = "slotHotkeySprite")]
    private static extern ref Sprite InvSlotHotkeySprite(Inventory? _);

    [UnsafeAccessor(UnsafeAccessorKind.StaticField, Name = "availableContextualOrder")]
    private static extern ref ValueTuple<Item, Identifier> InvAvailableContextualOrder(Inventory? _);

    [UnsafeAccessor(UnsafeAccessorKind.StaticField, Name = "slotIconTooltip")]
    private static extern ref LocalizedString InvSlotIconTooltip(Inventory? _);

    [UnsafeAccessor(UnsafeAccessorKind.StaticMethod, Name = "DrawItemStateIndicator")]
    private static extern void InvDrawItemStateIndicator(
        Inventory? _,
        SpriteBatch spriteBatch,
        Inventory? inventory,
        Sprite? indicatorSprite,
        Sprite? emptyIndicatorSprite,
        Rectangle containedIndicatorArea,
        float containedState,
        bool pulsate);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "character")]
    private static extern ref Character CharInvCharacter(CharacterInventory ci);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "screenResolution")]
    private static extern ref Point CharInvScreenResolution(CharacterInventory ci);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "layout")]
    private static extern ref CharacterInventory.Layout CharInvLayout(CharacterInventory ci);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "SetSlotPositions")]
    private static extern void CharInvSetSlotPositions(CharacterInventory ci, CharacterInventory.Layout layout);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "CalculateBackgroundFrame")]
    private static extern void CharInvCalcBgFrame(CharacterInventory ci);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "missions")]
    private static extern ref List<Mission> GameSessionMissions(GameSession gs);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "activeObjectiveEntities")]
    private static extern ref List<Character.ObjectiveEntity> CharActiveObjectiveEntities(Character c);

    [UnsafeAccessor(UnsafeAccessorKind.StaticField, Name = "orderIndicatorCount")]
    private static extern ref Dictionary<ISpatialEntity, int> HudOrderIndicatorCount(CharacterHUD? _);

    [UnsafeAccessor(UnsafeAccessorKind.StaticField, Name = "brokenItems")]
    private static extern ref List<Item> HudBrokenItems(CharacterHUD? _);

    [UnsafeAccessor(UnsafeAccessorKind.StaticField, Name = "focusedItem")]
    private static extern ref Item? HudFocusedItem(CharacterHUD? _);

    [UnsafeAccessor(UnsafeAccessorKind.StaticField, Name = "focusedItemOverlayTimer")]
    private static extern ref float HudFocusedItemOverlayTimer(CharacterHUD? _);

    [UnsafeAccessor(UnsafeAccessorKind.StaticField, Name = "lastHudTextsContextual")]
    private static extern ref bool HudLastTextsContextual(CharacterHUD? _);

    [UnsafeAccessor(UnsafeAccessorKind.StaticMethod, Name = "DrawOrderIndicator")]
    private static extern void HudDrawOrderIndicator(
        CharacterHUD? _,
        SpriteBatch spriteBatch,
        Camera cam,
        Character character,
        Order order,
        float iconAlpha,
        bool createOffset,
        float scaleMultiplier,
        bool overrideAlpha);

    [UnsafeAccessor(UnsafeAccessorKind.StaticMethod, Name = "DrawObjectiveIndicator")]
    private static extern void HudDrawObjectiveIndicator(
        CharacterHUD? _,
        SpriteBatch spriteBatch,
        Camera cam,
        Character character,
        Character.ObjectiveEntity objectiveEntity,
        float iconAlpha);

    [UnsafeAccessor(UnsafeAccessorKind.StaticMethod, Name = "DrawCharacterHoverTexts")]
    private static extern void HudDrawCharacterHoverTexts(CharacterHUD? _, SpriteBatch spriteBatch, Camera cam, Character character);

    [UnsafeAccessor(UnsafeAccessorKind.StaticMethod, Name = "LockInventory")]
    private static extern bool HudLockInventory(CharacterHUD? _, Character character);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "headEffectParameters")]
    private static extern ref SpriteBatch.EffectWithParams CharInfoHeadEffectParams(CharacterInfo ci);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "attachmentEffectParameters")]
    private static extern ref Dictionary<WearableType, SpriteBatch.EffectWithParams> CharInfoAttachmentEffectParams(CharacterInfo ci);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "tintMask")]
    private static extern ref Sprite? CharInfoTintMask(CharacterInfo ci);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "tintHighlightThreshold")]
    private static extern ref float CharInfoTintHighlightThreshold(CharacterInfo ci);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "tintHighlightMultiplier")]
    private static extern ref float CharInfoTintHighlightMultiplier(CharacterInfo ci);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_Deformation")]
    private static extern Vector2[,] SpriteDefGetDeformationArr(SpriteDeformation sd);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_Deformation")]
    private static extern void SpriteDefSetDeformationArr(SpriteDeformation sd, Vector2[,] value);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "GetDeformation")]
    private static extern void SpriteDefGetDeformation(SpriteDeformation sd, out Vector2[,] deformation, out float multiplier, bool flippedHorizontally, bool inverseY);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "spriteDeformations")]
    private static extern ref List<SpriteDeformation> LevelObjSpriteDeformations(LevelObject lo);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_CurrentSpriteDeformation")]
    private static extern void LevelObjSetCurrentDeformation(LevelObject lo, Vector2[,] value);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "uniqueSpriteDeformations")]
    private static extern ref List<SpriteDeformation> BgCreatureUniqueDeformations(BackgroundCreature bc);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "spriteDeformations")]
    private static extern ref List<SpriteDeformation> BgCreatureSpriteDeformations(BackgroundCreature bc);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "lightSpriteDeformations")]
    private static extern ref List<SpriteDeformation> BgCreatureLightDeformations(BackgroundCreature bc);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_CurrentSpriteDeformation")]
    private static extern void BgCreatureSetCurrentDeformation(BackgroundCreature bc, Vector2[,] value);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_CurrentLightSpriteDeformation")]
    private static extern void BgCreatureSetCurrentLightDeformation(BackgroundCreature bc, Vector2[,] value);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "hideItems")]
    private static extern ref bool ItemContainerHideItems(ItemContainer ic);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "spriteColor")]
    private static extern ref Color ItemSpriteColorField(Item item);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "spriteAnimState")]
    private static extern ref Dictionary<DecorativeSprite, DecorativeSprite.State> ItemSpriteAnimState(Item item);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "activeSprite")]
    private static extern ref Sprite? ItemActiveSpriteField(Item item);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "ownInventory")]
    private static extern ref ItemInventory? ItemOwnInventoryField(Item item);

    private sealed class CharInfoTintBoxCache
    {
        public float LastThreshold = float.NaN;
        public object? BoxedThreshold;
        public float LastMultiplier = float.NaN;
        public object? BoxedMultiplier;
    }

    private struct LimbDeformSlot
    {
        public double TotalTime;
        public Vector2 Size;
        public List<SpriteDeformation>? ActiveListRef;
        public int ActiveCount;
        public bool FlippedHorizontally;
        public bool Valid;
        public Vector2[,]? Buffer;
    }

    private sealed class CachedLimbDeform
    {
        public LimbDeformSlot Normal;
        public LimbDeformSlot InvertedY;
    }

    private static ConditionalWeakTable<CharacterInfo, CharInfoTintBoxCache>? charInfoTintBoxCaches;
    private static ConditionalWeakTable<Limb, CachedLimbDeform>? limbDeformCaches;
    private static bool cachedWalletValid;
    private static int cachedWalletAmount;
    private static int cachedWalletLangVer = -1;
    private static ScalableFont? cachedWalletFont;
    private static uint cachedWalletFontSize;
    private static LocalizedString cachedWalletStr = LocalizedString.EmptyString;
    private static Vector2 cachedWalletSize;
    private static Func<ItemContainer, int>? itemContainerGetContainedCount;
    private static Type? positionalDeformationType;
    private static Type? customDeformationType;
    private static Type? motionSensorType;
    private static Action<LevelObject, SpriteDeformation, float>? levelObjUpdatePositionalDeformation;

    private sealed class PerfRingEntry
    {
        public readonly string Key;
        public readonly long[] Samples = new long[PerformanceCounter.MaximumSamples];
        public int Head;
        public int Count;
        public long Sum;
        public long AvgTicks;
        public bool HasAverage;

        public PerfRingEntry(string key) { Key = key; }
    }

    private sealed class PerfCounterState
    {
        public const int FastSlotMask = 63;
        public readonly PerfRingEntry?[] FastSlots = new PerfRingEntry?[FastSlotMask + 1];
        public readonly Dictionary<string, PerfRingEntry> Entries = new(32, StringComparer.Ordinal);

        public PerfRingEntry GetOrCreate(PerformanceCounter pc, string key, int slotIdx)
        {
            if (!Entries.TryGetValue(key, out PerfRingEntry? entry))
            {
                entry = new PerfRingEntry(key);
                Dictionary<string, Queue<long>> vanillaQueues = PerfElapsedTicks(pc);
                if (vanillaQueues.TryGetValue(key, out Queue<long>? existingQ) && existingQ != null && existingQ.Count > 0)
                {
                    int qCount = existingQ.Count;
                    int skip = qCount > PerformanceCounter.MaximumSamples ? qCount - PerformanceCounter.MaximumSamples : 0;
                    int idx = 0;
                    long sum = 0;
                    foreach (long val in existingQ)
                    {
                        if (skip > 0) { skip--; continue; }
                        entry.Samples[idx++] = val;
                        sum += val;
                    }
                    entry.Count = idx;
                    entry.Head = 0;
                    entry.Sum = sum;
                }
                Dictionary<string, long> vanillaAvg = PerfAvgTicks(pc);
                if (vanillaAvg.TryGetValue(key, out long existingAvg))
                {
                    entry.AvgTicks = existingAvg;
                    entry.HasAverage = true;
                }
                Entries[key] = entry;
            }
            FastSlots[slotIdx] = entry;
            return entry;
        }
    }

    private static ConditionalWeakTable<PerformanceCounter, PerfCounterState>? perfStates;
    private static PerformanceCounter? lastPerfCounter;
    private static PerfCounterState? lastPerfState;

    private sealed class CharFrontCache
    {
        public string? DisplayName;
        public bool IsDisguised;
        public string? Title;
        public int LanguageVersion;
        public ScalableFont? BaseFont;
        public ScalableFont? ResolvedFont;
        public uint BaseFontSize;
        public uint ResolvedFontSize;
        public string FormattedName = string.Empty;
        public Vector2 MeasuredSize;
    }

    private const float CharDrawFrontBaseMargin = 350.0f;
    private const float CharDrawFrontZoomMargin = 250.0f;

    private static ConditionalWeakTable<Character, CharFrontCache>? charFrontCaches;
    private static Identifier[]? campaignBubbleIds;
    private static Identifier[]? campaignIconIds;
    private static Identifier[]? petIconIds;
    private static readonly Identifier AirlockIdentifier = "airlock".ToIdentifier();

    private sealed class CampaignDrawCache
    {
        public CampaignMode.TransitionType Transition;
        public string? LocationName;
        public bool CanManageMap;
        public bool IsOutpostLeave;
        public int LanguageVersion = -1;
        public ScalableFont? FontRef;
        public uint FontSize;
        public int ButtonWidth = -1;
        public LocalizedString ButtonText = LocalizedString.EmptyString;
        public string LimitedText = string.Empty;
        public LocalizedString LimitedLocalized = LocalizedString.EmptyString;
        public RichString SalvageTooltip = RichString.Rich(string.Empty);
        public int SalvageTooltipLangVer = -1;
    }

    private static ConditionalWeakTable<CampaignMode, CampaignDrawCache>? campaignDrawCaches;

    private sealed class GuiStyleCacheEntry
    {
        public Identifier[]? Hierarchy;
        public PrefabSelector<GUIComponentStyle>? RootSelector;
        public List<GUIComponentStyle>? RootOverrides;
        public GUIComponentStyle? RootStyle;
        public ContentFile? TopOverrideFile;
        public GUIComponentStyle? ResolvedStyle;
    }

    private static ConditionalWeakTable<GUIComponent, GuiStyleCacheEntry>? guiStyleCaches;

    private sealed class FontAsciiCache
    {
        public readonly ScalableFont.GlyphData[] Glyphs = new ScalableFont.GlyphData[128];
        public uint CachedSize;
        public int CachedTexCoordsCount = -1;
        public Texture2D? CachedFirstTex;
    }

    private static ConditionalWeakTable<ScalableFont, FontAsciiCache>? fontAsciiCaches;

    private static ConcurrentDictionary<Identifier, PrefabSelector<GUIComponentStyle>>? componentStylesRawDict;
    private static Func<PrefabSelector<GUIComponentStyle>, GUIComponentStyle?>? getStyleSelectorBase;
    private static Func<PrefabSelector<GUIComponentStyle>, List<GUIComponentStyle>>? getStyleSelectorOverrides;
    private static Type? pvpModeType;
    private static Type? salvageMissionType;
    private static Type? sprayerType;
    private static Type? tutorialModeType;
    private static Func<Mission, bool>? salvageAnyTargetNeedsRetrieve;
    private static Func<bool>? objectiveManagerAllCompleted;
    private static Func<Character, int>? getCharGuiMessagesCount;
    private static Func<bool>? healingIsOnCooldown;
    private static Func<float>? healingNormalizedCooldown;
    private static Func<bool>? pluginDataIsCacheInvalidated;
    private static Func<object?>? pluginDataGetCachedDelegatesObj;
    private static Func<ImmutableHashSet<PluginDrawSlotBackgroundDelegate>>? pluginDataGetBgHooks;
    private static Func<ImmutableHashSet<PluginDrawSlotForegroundDelegate>>? pluginDataGetFgHooks;
    private static Action<SpriteBatch, Camera, Character>? drawInteractionLabels;

    private static object? lastPluginCachedDelegatesRef;
    private static PluginDrawSlotBackgroundDelegate[] cachedDrawSlotBgHooks = Array.Empty<PluginDrawSlotBackgroundDelegate>();
    private static PluginDrawSlotForegroundDelegate[] cachedDrawSlotFgHooks = Array.Empty<PluginDrawSlotForegroundDelegate>();

    private readonly struct TintParamsKey : IEquatable<TintParamsKey>
    {
        public readonly Texture2D BaseTex;
        public readonly Texture2D MaskTex;
        public readonly Texture2D CutoffTex;
        public readonly int RatioBits;
        public readonly int ThresholdBits;
        public readonly int MultBits;

        public TintParamsKey(
            Texture2D baseTex,
            Texture2D maskTex,
            Texture2D cutoffTex,
            int ratioBits,
            int thresholdBits,
            int multBits)
        {
            BaseTex = baseTex;
            MaskTex = maskTex;
            CutoffTex = cutoffTex;
            RatioBits = ratioBits;
            ThresholdBits = thresholdBits;
            MultBits = multBits;
        }

        public bool Equals(TintParamsKey other)
        {
            return ReferenceEquals(BaseTex, other.BaseTex) &&
                   ReferenceEquals(MaskTex, other.MaskTex) &&
                   ReferenceEquals(CutoffTex, other.CutoffTex) &&
                   RatioBits == other.RatioBits &&
                   ThresholdBits == other.ThresholdBits &&
                   MultBits == other.MultBits;
        }

        public override bool Equals(object? obj) => obj is TintParamsKey other && Equals(other);

        public override int GetHashCode()
        {
            int h = RuntimeHelpers.GetHashCode(BaseTex);
            h = (h * 397) ^ RuntimeHelpers.GetHashCode(MaskTex);
            h = (h * 397) ^ RuntimeHelpers.GetHashCode(CutoffTex);
            h = (h * 397) ^ RatioBits;
            h = (h * 397) ^ ThresholdBits;
            h = (h * 397) ^ MultBits;
            return h;
        }
    }

    private const int MaxTintParamsInternEntries = 512;
    private static readonly Dictionary<TintParamsKey, Dictionary<string, object>> tintParamsIntern = new(64);
    private static Dictionary<string, object>? huskParamsIntern;
    private static Texture2D? huskParamsWhiteTex;

    private static readonly object BoxedOneFloat = 1.0f;
    private static readonly string[] StackCountStrings = BuildStackCountStrings();
    private static readonly Identifier ContainedStateDefaultId = "ContainedStateIndicator.Default".ToIdentifier();
    private static readonly Identifier InnerGlowSmallId = "InnerGlowSmall".ToIdentifier();
    private static readonly Identifier LockIconId = "LockIcon".ToIdentifier();
    private static readonly InvSlotType[] HealthInterfaceIndividualFlags =
    {
        InvSlotType.HealthInterface,
        InvSlotType.RightHandProsthetic,
        InvSlotType.LeftHandProsthetic,
        InvSlotType.RightLegProsthetic,
        InvSlotType.LeftLegProsthetic
    };

    private static ContentFile? cachedNamedStyleOverrideFile;
    private static GUIComponentStyle? cachedContainedDefaultStyle;
    private static bool cachedContainedDefaultStyleValid;
    private static GUIComponentStyle? cachedInnerGlowSmallStyle;
    private static bool cachedInnerGlowSmallStyleValid;
    private static GUIComponentStyle? cachedLockIconStyle;
    private static bool cachedLockIconStyleValid;

    private static MethodBase? trackedPerfAdd;
    private static MethodBase? trackedPerfGetAvg;
    private static MethodBase? trackedCharDrawFront;
    private static MethodBase? trackedCharDrawGuiMessages;
    private static MethodBase? trackedCharHudDraw;
    private static MethodBase? trackedCharInvDrawOwn;
    private static MethodBase? trackedInvDrawSlot;
    private static Func<bool, bool>? ndyFilterDisabledNames;
    private static Func<bool, bool>? ndyFilterHealthBar;
    private static readonly VertexPositionColorTexture[] pbQuadVerts = new VertexPositionColorTexture[4];
    private static MethodBase? trackedCampaignDraw;
    private static MethodBase? trackedGuiGetStyle;
    private static MethodBase? trackedFromHierarchy;
    private static MethodBase? trackedGuiCompDraw;
    private static MethodBase? trackedPbGetSliderRect;
    private static MethodBase? trackedPbDraw;
    private static MethodBase? trackedListBoxDraw;
    private static MethodBase? trackedFontUpper;
    private static MethodBase? trackedFontGetGlyph;
    private static MethodBase? trackedFontMeasure;
    private static MethodBase? trackedFontDrawSimple;
    private static MethodBase? trackedRagdollDepth;
    private static MethodBase? trackedLimbJointDraw;
    private static MethodBase? trackedLimbActiveWearables;
    private static MethodBase? trackedCharInfoDrawFg;
    private static MethodBase? trackedCharInfoSetHeadEff;
    private static MethodBase? trackedCharInfoSetAttachEff;
    private static MethodBase? trackedGuiGetChildByUserData;
    private static MethodBase? trackedGuiFindChildPred;
    private static MethodBase? trackedGuiFindChildObj;
    private static MethodBase? trackedSpriteDefGetDeformation;
    private static MethodBase? trackedLevelObjUpdateDeform;
    private static MethodBase? trackedBgCreatureUpdateDeform;
    private static MethodBase? trackedItemContainerIndicatorState;
    private static MethodBase? trackedItemDrawDecorative;
    private static MethodBase? trackedLightGetOffset;
    private static MethodBase? trackedRepairableDraw;
    private static MethodBase? trackedItemContainerDraw;
    private static MethodBase? trackedMotionSensorDraw;
    private static MethodBase? trackedWifiDraw;
    private static MethodBase? trackedTriggerDraw;

    private static bool canFastPerfCounter;
    private static bool canFastCharDrawFront;
    private static bool canFastCharDrawGuiMessages;
    private static bool canFastCharHudDraw;
    private static bool canFastCharInvDrawOwn;
    private static bool canFastInvDrawSlot;
    private static bool canFastCampaignDraw;
    private static bool canFastGuiStyle;
    private static bool canFastFromHierarchy;
    private static bool canFastGuiCompDraw;
    private static bool canFastProgressBar;
    private static bool canFastListBoxDraw;
    private static bool canFastScalableFont;
    private static bool canFastRagdollDepth;
    private static bool canSkipEmptyLimbJointDraw;
    private static bool canFastLimbWearables;
    private static bool canFastCharInfoDrawFg;
    private static bool canFastCharInfoTintEffects;
    private static bool canFastGuiChildLookup;
    private static bool canFastSpriteDeformation;
    private static bool canFastItemContainerIndicator;
    private static bool canFastItemDrawDecorative;
    private static bool canFastLightOffset;
    private static bool canSkipRepairableDraw;
    private static bool canSkipItemContainerDraw;
    private static bool canSkipMotionSensorDraw;
    private static bool canSkipWifiDraw;
    private static bool canSkipTriggerDraw;

    private static bool charHudTranspilerApplied;
    private static bool ragdollDrawTranspilerApplied;
    private static bool ragdollUpdateTranspilerApplied;
    private static bool limbDrawTranspilerApplied;
    internal static bool LimbTintTranspilerApplied { get; private set; }
    internal static bool LimbDeformCacheTranspilerApplied { get; private set; }
    private static bool limbDrawWearableTranspilerApplied;
    private static bool limbCalcDrawTranspilerApplied;
    private static bool doorDrawTranspilerApplied;
    internal static bool GuiDrawIndicatorTranspilerApplied { get; private set; }
    internal static bool ItemContainerDrawTranspilerApplied { get; private set; }
    internal static bool ItemDrawTranspilerApplied { get; private set; }
    internal static bool ItemDrawLayerFastApplied { get; private set; }
    internal static bool ItemDrawDecoSkipApplied { get; private set; }
    internal static bool StructureDrawTranspilerApplied { get; private set; }
    internal static bool StructureDrawTrigFastApplied { get; private set; }
    internal static bool StructureDrawApplyRemoved { get; private set; }
    internal static bool LimbDrawBodyFreshApplied { get; private set; }
    internal static bool PhysicsBodyDrawTranspilerApplied { get; private set; }
    internal static bool WireDrawTranspilerApplied { get; private set; }

    internal readonly ref struct FreshCharacterBodyScope
    {
        private readonly bool previousFresh;

        internal FreshCharacterBodyScope(bool fresh)
        {
            previousFresh = inDrawMapCharactersBodyFresh;
            inDrawMapCharactersBodyFresh = fresh;
        }

        public void Dispose()
        {
            inDrawMapCharactersBodyFresh = previousFresh;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static FreshCharacterBodyScope EnterFreshCharacterBodyScope(bool fresh) => new(fresh);

    private static bool inDrawMapCharactersBodyFresh;
    private static PhysicsBody? freshDrawPosBody;
    private static int physicsBodyDrawTranspiledCount;

    internal static long FastPerfCalls;
    internal static long CulledCharDrawFronts;
    internal static long CachedCharNameHits;
    internal static long SkippedPbScissorFlushes;
    internal static long SkippedLbScissorFlushes;
    internal static long FastGuiCompDraws;
    internal static long FastFontAsciiCalls;
    internal static long FastRagdollDepthExits;
    internal static long FastLimbWearableHits;
    internal static long FastCharHudDraws;
    internal static long FastCharInvDraws;
    internal static long FastInvSlotDraws;
    internal static long SkippedEmptyCharGuiMessages;
    internal static long ZeroBoxLimbTintCalls;
    internal static long FastGuiChildLookups;
    internal static long ReusedDeformBuffers;
    internal static long CachedLimbDeformHits;
    internal static long SkippedDrawableComponents;
    internal static long SkippedRedundantBodyUpdates;
#endif

    private static bool patched;
    private static int patchedCount;

    public string Name => "ClientDrawCoreOpt";
    public int PatchedCount => patchedCount;

#if CLIENT
    public bool IncludeInProfilerSummary(bool isSkipped) => true;

    private static bool HasCharDrawFrontOnlyAllowedPatches(MethodBase? method)
    {
        static bool ClearNdyAndFail()
        {
            ndyFilterDisabledNames = null;
            ndyFilterHealthBar = null;
            return false;
        }

        ndyFilterDisabledNames = null;
        ndyFilterHealthBar = null;
        if (method == null) { return false; }
        Patches? info = Harmony.GetPatchInfo(method);
        if (info == null) { return true; }
        if (info.Finalizers.Count > 0 || info.ILManipulators.Count > 0) { return false; }

        for (int i = 0; i < info.Prefixes.Count; i++)
        {
            string owner = info.Prefixes[i].owner;
            if (!owner.StartsWith("BaroTurbo.", StringComparison.Ordinal) && owner != "LuaCsForBarotrauma.Events")
            {
                return false;
            }
        }
        for (int i = 0; i < info.Postfixes.Count; i++)
        {
            string owner = info.Postfixes[i].owner;
            if (!owner.StartsWith("BaroTurbo.", StringComparison.Ordinal) && owner != "LuaCsForBarotrauma.Events")
            {
                return false;
            }
        }

        for (int i = 0; i < info.Transpilers.Count; i++)
        {
            Patch tp = info.Transpilers[i];
            if (tp.owner.StartsWith("BaroTurbo.", StringComparison.Ordinal)) { continue; }
            if (tp.owner != "notdeadyet.crewdiscovery" || !ThirdPartyModFingerprintGuard.Enabled)
            {
                return ClearNdyAndFail();
            }

            Type? ndyType = tp.PatchMethod?.DeclaringType;
            MethodInfo? mFilterNames = ndyType?.GetMethod("FilterDisabledNames", AF, null, new[] { typeof(bool) }, null);
            MethodInfo? mFilterHealth = ndyType?.GetMethod("FilterHealthBar", AF, null, new[] { typeof(bool) }, null);
            bool okTranspiler = ThirdPartyModFingerprintGuard.VerifyCSharpMethod("NotDeadYet::WorldHudTranspiler", tp.PatchMethod);
            bool okFilterNames = ThirdPartyModFingerprintGuard.VerifyCSharpMethod("NotDeadYet::FilterDisabledNames", mFilterNames);
            bool okFilterHealth = ThirdPartyModFingerprintGuard.VerifyCSharpMethod("NotDeadYet::FilterHealthBar", mFilterHealth);
            if (!okTranspiler || !okFilterNames || !okFilterHealth ||
                mFilterNames == null || !mFilterNames.IsStatic || mFilterNames.ReturnType != typeof(bool) ||
                mFilterHealth == null || !mFilterHealth.IsStatic || mFilterHealth.ReturnType != typeof(bool))
            {
                return ClearNdyAndFail();
            }

            try
            {
                ndyFilterDisabledNames = (Func<bool, bool>)mFilterNames.CreateDelegate(typeof(Func<bool, bool>));
                ndyFilterHealthBar = (Func<bool, bool>)mFilterHealth.CreateDelegate(typeof(Func<bool, bool>));
            }
            catch
            {
                return ClearNdyAndFail();
            }
        }

        return true;
    }
#endif

    private static void RefreshExternalPatchSafety()
    {
        canFastTextCategories = PatchSafety.HasOnlyKnownPatches(trackedGetSpecialCats, PatchAllow.LuaCs);
#if CLIENT
        canFastPerfCounter = PatchSafety.HasOnlyKnownPatches(trackedPerfAdd, PatchAllow.LuaCs)
            && PatchSafety.HasOnlyKnownPatches(trackedPerfGetAvg, PatchAllow.LuaCs);
        canFastCharDrawFront = HasCharDrawFrontOnlyAllowedPatches(trackedCharDrawFront);
        canFastCharDrawGuiMessages = PatchSafety.HasOnlyKnownPatches(trackedCharDrawGuiMessages, PatchAllow.LuaCs);
        canFastCharHudDraw = PatchSafety.HasOnlyKnownPatches(trackedCharHudDraw, PatchAllow.LuaCs | PatchAllow.BaroTurboTranspilers);
        canFastCharInvDrawOwn = PatchSafety.HasOnlyKnownPatches(trackedCharInvDrawOwn, PatchAllow.LuaCs);
        canFastInvDrawSlot = PatchSafety.HasOnlyKnownPatches(trackedInvDrawSlot, PatchAllow.LuaCs | PatchAllow.NeurotraumaProstheticSlot);
        canFastCampaignDraw = PatchSafety.HasOnlyKnownPatches(trackedCampaignDraw, PatchAllow.LuaCs);
        canFastGuiStyle = PatchSafety.HasOnlyKnownPatches(trackedGuiGetStyle, PatchAllow.LuaCs);
        canFastFromHierarchy = PatchSafety.HasOnlyKnownPatches(trackedFromHierarchy, PatchAllow.LuaCs);
        canFastGuiCompDraw = PatchSafety.HasOnlyKnownPatches(trackedGuiCompDraw, PatchAllow.LuaCs);
        canFastProgressBar = PatchSafety.HasOnlyKnownPatches(trackedPbGetSliderRect, PatchAllow.LuaCs)
            && PatchSafety.HasOnlyKnownPatches(trackedPbDraw, PatchAllow.LuaCs);
        canFastListBoxDraw = PatchSafety.HasOnlyKnownPatches(trackedListBoxDraw, PatchAllow.LuaCs);
        canFastScalableFont = PatchSafety.HasOnlyKnownPatches(trackedFontUpper, PatchAllow.LuaCs)
            && PatchSafety.HasOnlyKnownPatches(trackedFontGetGlyph, PatchAllow.LuaCs)
            && PatchSafety.HasOnlyKnownPatches(trackedFontMeasure, PatchAllow.LuaCs)
            && PatchSafety.HasOnlyKnownPatches(trackedFontDrawSimple, PatchAllow.LuaCs);
        canFastRagdollDepth = PatchSafety.HasOnlyKnownPatches(trackedRagdollDepth, PatchAllow.LuaCs);
        canSkipEmptyLimbJointDraw = PatchSafety.HasOnlyKnownPatches(trackedLimbJointDraw, PatchAllow.LuaCs);
        canFastLimbWearables = PatchSafety.HasOnlyKnownPatches(trackedLimbActiveWearables, PatchAllow.LuaCs);
        canFastCharInfoDrawFg = PatchSafety.HasOnlyKnownPatches(trackedCharInfoDrawFg, PatchAllow.LuaCs);
        canFastCharInfoTintEffects = PatchSafety.HasOnlyKnownPatches(trackedCharInfoSetHeadEff, PatchAllow.LuaCs)
            && PatchSafety.HasOnlyKnownPatches(trackedCharInfoSetAttachEff, PatchAllow.LuaCs);
        canFastGuiChildLookup = PatchSafety.HasOnlyKnownPatches(trackedGuiGetChildByUserData, PatchAllow.LuaCs)
            && PatchSafety.HasOnlyKnownPatches(trackedGuiFindChildPred, PatchAllow.LuaCs)
            && PatchSafety.HasOnlyKnownPatches(trackedGuiFindChildObj, PatchAllow.LuaCs);
        canFastSpriteDeformation = PatchSafety.HasOnlyKnownPatches(trackedSpriteDefGetDeformation, PatchAllow.LuaCs)
            && PatchSafety.HasOnlyKnownPatches(trackedLevelObjUpdateDeform, PatchAllow.LuaCs)
            && PatchSafety.HasOnlyKnownPatches(trackedBgCreatureUpdateDeform, PatchAllow.LuaCs);
        canFastItemContainerIndicator = PatchSafety.HasOnlyKnownPatches(trackedItemContainerIndicatorState, PatchAllow.LuaCs);
        canFastItemDrawDecorative = PatchSafety.HasOnlyKnownPatches(trackedItemDrawDecorative, PatchAllow.LuaCs);
        canFastLightOffset = PatchSafety.HasOnlyKnownPatches(trackedLightGetOffset, PatchAllow.LuaCs);
        canSkipRepairableDraw = PatchSafety.HasOnlyKnownPatches(trackedRepairableDraw, PatchAllow.LuaCs);
        canSkipItemContainerDraw = PatchSafety.HasOnlyKnownPatches(trackedItemContainerDraw, PatchAllow.LuaCs);
        canSkipMotionSensorDraw = PatchSafety.HasOnlyKnownPatches(trackedMotionSensorDraw, PatchAllow.LuaCs);
        canSkipWifiDraw = PatchSafety.HasOnlyKnownPatches(trackedWifiDraw, PatchAllow.LuaCs);
        canSkipTriggerDraw = PatchSafety.HasOnlyKnownPatches(trackedTriggerDraw, PatchAllow.LuaCs);
#endif
    }

    private static byte[]? BuildCharCategoryBlockLut()
    {
        byte[] lut = new byte[4096];

        static bool FillRange(byte[] table, UnicodeRange r, TextManager.SpeciallyHandledCharCategory cat)
        {
            if ((r.FirstCodePoint & 15) != 0 || (r.Length & 15) != 0) { return false; }
            int startBlock = r.FirstCodePoint >> 4;
            int endBlock = (r.FirstCodePoint + r.Length) >> 4;
            if (startBlock < 0 || endBlock > 4096) { return false; }
            byte flag = (byte)cat;
            for (int b = startBlock; b < endBlock; b++)
            {
                table[b] |= flag;
            }
            return true;
        }

        // Exact ranges from BarotraumaShared/SharedSource/Text/TextManager.cs lines 70-95
        UnicodeRange[] cjkRanges =
        {
            UnicodeRanges.HalfwidthandFullwidthForms,
            UnicodeRanges.HangulJamo,
            UnicodeRanges.HangulCompatibilityJamo,
            UnicodeRanges.CjkRadicalsSupplement,
            UnicodeRanges.CjkSymbolsandPunctuation,
            UnicodeRanges.EnclosedCjkLettersandMonths,
            UnicodeRanges.CjkCompatibility,
            UnicodeRanges.CjkUnifiedIdeographsExtensionA,
            UnicodeRanges.CjkUnifiedIdeographs,
            UnicodeRanges.HangulSyllables,
            UnicodeRanges.CjkCompatibilityForms,
            UnicodeRanges.BlockElements
        };
        UnicodeRange[] japaneseRanges =
        {
            UnicodeRanges.Hiragana,
            UnicodeRanges.Katakana
        };
        UnicodeRange[] cyrillicRanges =
        {
            UnicodeRanges.Cyrillic,
            UnicodeRanges.CyrillicSupplement,
            UnicodeRanges.CyrillicExtendedA,
            UnicodeRanges.CyrillicExtendedB,
            UnicodeRanges.CyrillicExtendedC
        };

        for (int i = 0; i < cjkRanges.Length; i++)
        {
            if (!FillRange(lut, cjkRanges[i], TextManager.SpeciallyHandledCharCategory.CJK)) { return null; }
        }
        for (int i = 0; i < japaneseRanges.Length; i++)
        {
            if (!FillRange(lut, japaneseRanges[i], TextManager.SpeciallyHandledCharCategory.Japanese)) { return null; }
        }
        for (int i = 0; i < cyrillicRanges.Length; i++)
        {
            if (!FillRange(lut, cyrillicRanges[i], TextManager.SpeciallyHandledCharCategory.Cyrillic)) { return null; }
        }

        for (int b = 0; b < 64; b++)
        {
            if (lut[b] != 0) { return null; }
        }

        return lut;
    }

#if CLIENT
    private static void InitStaticClientTables()
    {
        CampaignMode.InteractionType[] interactionTypes = Enum.GetValues<CampaignMode.InteractionType>();
        int maxInteraction = 0;
        for (int i = 0; i < interactionTypes.Length; i++)
        {
            int v = (int)interactionTypes[i];
            if (v > maxInteraction) { maxInteraction = v; }
        }
        var bubbles = new Identifier[maxInteraction + 1];
        var icons = new Identifier[maxInteraction + 1];
        for (int i = 0; i < interactionTypes.Length; i++)
        {
            int v = (int)interactionTypes[i];
            if (v >= 0)
            {
                string name = interactionTypes[i].ToString();
                bubbles[v] = ("CampaignInteractionBubble." + name).ToIdentifier();
                icons[v] = ("CampaignInteractionIcon." + name).ToIdentifier();
            }
        }
        campaignBubbleIds = bubbles;
        campaignIconIds = icons;

        PetBehavior.StatusIndicatorType[] petTypes = Enum.GetValues<PetBehavior.StatusIndicatorType>();
        int maxPet = 0;
        for (int i = 0; i < petTypes.Length; i++)
        {
            int v = (int)petTypes[i];
            if (v > maxPet) { maxPet = v; }
        }
        var pets = new Identifier[maxPet + 1];
        for (int i = 0; i < petTypes.Length; i++)
        {
            int v = (int)petTypes[i];
            if (v >= 0)
            {
                pets[v] = ("PetIcon." + petTypes[i].ToString()).ToIdentifier();
            }
        }
        petIconIds = pets;
    }

    private static void InitInternalBaroHelpers()
    {
        Assembly baroAsm = typeof(GameMain).Assembly;

        componentStylesRawDict = AccessTools.Field(typeof(PrefabCollection<GUIComponentStyle>), "prefabs")
            ?.GetValue(GUIStyle.ComponentStyles) as ConcurrentDictionary<Identifier, PrefabSelector<GUIComponentStyle>>;

        Type selType = typeof(PrefabSelector<GUIComponentStyle>);
        FieldInfo? fBase = selType.GetField("basePrefabInternal", AF);
        if (fBase != null)
        {
            var dm = new DynamicMethod(
                "BaroTurbo_GetStyleSelectorBase",
                typeof(GUIComponentStyle),
                new[] { selType },
                selType,
                skipVisibility: true);
            ILGenerator il = dm.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldfld, fBase);
            il.Emit(OpCodes.Ret);
            getStyleSelectorBase = (Func<PrefabSelector<GUIComponentStyle>, GUIComponentStyle?>)dm.CreateDelegate(typeof(Func<PrefabSelector<GUIComponentStyle>, GUIComponentStyle?>));
        }

        FieldInfo? fOverrides = selType.GetField("overrides", AF);
        if (fOverrides != null)
        {
            var dm = new DynamicMethod(
                "BaroTurbo_GetStyleSelectorOverrides",
                typeof(List<GUIComponentStyle>),
                new[] { selType },
                selType,
                skipVisibility: true);
            ILGenerator il = dm.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldfld, fOverrides);
            il.Emit(OpCodes.Ret);
            getStyleSelectorOverrides = (Func<PrefabSelector<GUIComponentStyle>, List<GUIComponentStyle>>)dm.CreateDelegate(typeof(Func<PrefabSelector<GUIComponentStyle>, List<GUIComponentStyle>>));
        }

        pvpModeType = baroAsm.GetType("Barotrauma.PvPMode");
        salvageMissionType = baroAsm.GetType("Barotrauma.SalvageMission");
        if (salvageMissionType != null)
        {
            MethodInfo? mGetAnyTarget = salvageMissionType.GetProperty("AnyTargetNeedsToBeRetrievedToSub", AF)?.GetGetMethod(true);
            if (mGetAnyTarget != null)
            {
                var dm = new DynamicMethod(
                    "BaroTurbo_SalvageAnyTarget",
                    typeof(bool),
                    new[] { typeof(Mission) },
                    salvageMissionType,
                    skipVisibility: true);
                ILGenerator il = dm.GetILGenerator();
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Castclass, salvageMissionType);
                il.Emit(OpCodes.Callvirt, mGetAnyTarget);
                il.Emit(OpCodes.Ret);
                salvageAnyTargetNeedsRetrieve = (Func<Mission, bool>)dm.CreateDelegate(typeof(Func<Mission, bool>));
            }
        }

        Type? objMgrType = baroAsm.GetType("Barotrauma.ObjectiveManager");
        MethodInfo? mAllComp = objMgrType?.GetMethod("AllActiveObjectivesCompleted", AF, null, Type.EmptyTypes, null);
        if (mAllComp != null && mAllComp.IsStatic)
        {
            objectiveManagerAllCompleted = (Func<bool>)Delegate.CreateDelegate(typeof(Func<bool>), mAllComp);
        }

        sprayerType = baroAsm.GetType("Barotrauma.Items.Components.Sprayer");
        tutorialModeType = baroAsm.GetType("Barotrauma.TutorialMode");

        FieldInfo? fGuiMessages = typeof(Character).GetField("guiMessages", AF);
        MethodInfo? mGuiMsgsCount = fGuiMessages?.FieldType.GetProperty("Count")?.GetGetMethod();
        if (fGuiMessages != null && mGuiMsgsCount != null)
        {
            var dm = new DynamicMethod(
                "BaroTurbo_CharGuiMessagesCount",
                typeof(int),
                new[] { typeof(Character) },
                typeof(Character),
                skipVisibility: true);
            ILGenerator il = dm.GetILGenerator();
            Label nonNull = il.DefineLabel();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldfld, fGuiMessages);
            il.Emit(OpCodes.Dup);
            il.Emit(OpCodes.Brtrue_S, nonNull);
            il.Emit(OpCodes.Pop);
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Ret);
            il.MarkLabel(nonNull);
            il.Emit(OpCodes.Callvirt, mGuiMsgsCount);
            il.Emit(OpCodes.Ret);
            getCharGuiMessagesCount = (Func<Character, int>)dm.CreateDelegate(typeof(Func<Character, int>));
        }

        Type? healingCdType = baroAsm.GetType("Barotrauma.HealingCooldown");
        MethodInfo? mHealingOnCd = healingCdType?.GetProperty("IsOnCooldown", AF)?.GetGetMethod(true);
        MethodInfo? mHealingNormCd = healingCdType?.GetProperty("NormalizedCooldown", AF)?.GetGetMethod(true);
        if (mHealingOnCd != null && mHealingOnCd.IsStatic && mHealingNormCd != null && mHealingNormCd.IsStatic)
        {
            healingIsOnCooldown = (Func<bool>)Delegate.CreateDelegate(typeof(Func<bool>), mHealingOnCd);
            healingNormalizedCooldown = (Func<float>)Delegate.CreateDelegate(typeof(Func<float>), mHealingNormCd);
        }

        Type? pluginDataType = baroAsm.GetType("Barotrauma.PluginData");
        FieldInfo? fPluginCacheInv = pluginDataType?.GetField("cacheInvalidated", AF);
        FieldInfo? fPluginCachedDels = pluginDataType?.GetField("cachedDelegates", AF);
        MethodInfo? mPluginGetHooksGen = pluginDataType?.GetMethod("GetHooks", AF);
        if (pluginDataType != null && fPluginCacheInv != null && fPluginCachedDels != null &&
            mPluginGetHooksGen != null && mPluginGetHooksGen.IsStatic && mPluginGetHooksGen.IsGenericMethodDefinition)
        {
            var dmInv = new DynamicMethod("BaroTurbo_PluginCacheInv", typeof(bool), Type.EmptyTypes, pluginDataType, skipVisibility: true);
            ILGenerator ilInv = dmInv.GetILGenerator();
            ilInv.Emit(OpCodes.Ldsfld, fPluginCacheInv);
            ilInv.Emit(OpCodes.Ret);
            pluginDataIsCacheInvalidated = (Func<bool>)dmInv.CreateDelegate(typeof(Func<bool>));

            var dmDels = new DynamicMethod("BaroTurbo_PluginCachedDels", typeof(object), Type.EmptyTypes, pluginDataType, skipVisibility: true);
            ILGenerator ilDels = dmDels.GetILGenerator();
            ilDels.Emit(OpCodes.Ldsfld, fPluginCachedDels);
            ilDels.Emit(OpCodes.Ret);
            pluginDataGetCachedDelegatesObj = (Func<object?>)dmDels.CreateDelegate(typeof(Func<object?>));

            MethodInfo mGetBg = mPluginGetHooksGen.MakeGenericMethod(typeof(PluginDrawSlotBackgroundDelegate));
            pluginDataGetBgHooks = (Func<ImmutableHashSet<PluginDrawSlotBackgroundDelegate>>)Delegate.CreateDelegate(
                typeof(Func<ImmutableHashSet<PluginDrawSlotBackgroundDelegate>>), mGetBg);

            MethodInfo mGetFg = mPluginGetHooksGen.MakeGenericMethod(typeof(PluginDrawSlotForegroundDelegate));
            pluginDataGetFgHooks = (Func<ImmutableHashSet<PluginDrawSlotForegroundDelegate>>)Delegate.CreateDelegate(
                typeof(Func<ImmutableHashSet<PluginDrawSlotForegroundDelegate>>), mGetFg);
        }

        MethodInfo? mDrawLabels = typeof(InteractionLabelManager).GetMethod(
            "DrawLabels",
            AF,
            null,
            new[] { typeof(SpriteBatch), typeof(Camera), typeof(Character) },
            null);
        if (mDrawLabels != null && mDrawLabels.IsStatic)
        {
            drawInteractionLabels = (Action<SpriteBatch, Camera, Character>)Delegate.CreateDelegate(
                typeof(Action<SpriteBatch, Camera, Character>), mDrawLabels);
        }
    }

    private static string[] BuildStackCountStrings()
    {
        var arr = new string[100];
        for (int i = 0; i < arr.Length; i++)
        {
            arr[i] = "x" + i;
        }
        return arr;
    }
#endif

    public void Apply(Harmony harmony)
    {
        if (patched) { return; }
        int count = 0;

        try
        {
            charCategoryBlockLut = BuildCharCategoryBlockLut();
            MethodInfo? mGetSpecial = typeof(TextManager).GetMethod(
                nameof(TextManager.GetSpeciallyHandledCategories),
                AF,
                null,
                new[] { typeof(string) },
                null);
            if (mGetSpecial != null && charCategoryBlockLut != null)
            {
                trackedGetSpecialCats = mGetSpecial;
                harmony.Patch(mGetSpecial, prefix: new HarmonyMethod(typeof(ClientDrawCoreOpt), nameof(Pre_TextManager_GetSpeciallyHandledCategories)) { priority = Priority.Last });
                count++;
            }

#if CLIENT
            perfStates = new ConditionalWeakTable<PerformanceCounter, PerfCounterState>();
            charFrontCaches = new ConditionalWeakTable<Character, CharFrontCache>();
            campaignDrawCaches = new ConditionalWeakTable<CampaignMode, CampaignDrawCache>();
            guiStyleCaches = new ConditionalWeakTable<GUIComponent, GuiStyleCacheEntry>();
            fontAsciiCaches = new ConditionalWeakTable<ScalableFont, FontAsciiCache>();
            charInfoTintBoxCaches = new ConditionalWeakTable<CharacterInfo, CharInfoTintBoxCache>();
            limbDeformCaches = new ConditionalWeakTable<Limb, CachedLimbDeform>();
            InitStaticClientTables();
            InitInternalBaroHelpers();
            InitClientDrawHelpers();

            {
                MethodInfo? mAddTicks = typeof(PerformanceCounter).GetMethod(nameof(PerformanceCounter.AddElapsedTicks), AF, null, new[] { typeof(string), typeof(long) }, null);
                MethodInfo? mGetAvg = typeof(PerformanceCounter).GetMethod(nameof(PerformanceCounter.GetAverageElapsedMillisecs), AF, null, new[] { typeof(string) }, null);
                if (mAddTicks != null && mGetAvg != null)
                {
                    trackedPerfAdd = mAddTicks;
                    trackedPerfGetAvg = mGetAvg;
                    harmony.Patch(mAddTicks, prefix: new HarmonyMethod(typeof(ClientDrawCoreOpt), nameof(Pre_PerformanceCounter_AddElapsedTicks)) { priority = Priority.Last });
                    harmony.Patch(mGetAvg, prefix: new HarmonyMethod(typeof(ClientDrawCoreOpt), nameof(Pre_PerformanceCounter_GetAverageElapsedMillisecs)) { priority = Priority.Last });
                    count += 2;
                }
            }

            {
                MethodInfo? mDrawFront = typeof(Character).GetMethod(nameof(Character.DrawFront), AF, null, new[] { typeof(SpriteBatch), typeof(Camera) }, null);
                if (mDrawFront != null)
                {
                    trackedCharDrawFront = mDrawFront;
                    harmony.Patch(mDrawFront, prefix: new HarmonyMethod(typeof(ClientDrawCoreOpt), nameof(Pre_Character_DrawFront)) { priority = Priority.Last });
                    count++;
                }

                MethodInfo? mDrawGuiMsgs = typeof(Character).GetMethod(nameof(Character.DrawGUIMessages), AF, null, new[] { typeof(SpriteBatch), typeof(Camera) }, null);
                if (mDrawGuiMsgs != null && getCharGuiMessagesCount != null)
                {
                    trackedCharDrawGuiMessages = mDrawGuiMsgs;
                    harmony.Patch(mDrawGuiMsgs, prefix: new HarmonyMethod(typeof(ClientDrawCoreOpt), nameof(Pre_Character_DrawGUIMessages)) { priority = Priority.Last });
                    count++;
                }
            }

            {
                MethodInfo? mHudDraw = typeof(CharacterHUD).GetMethod(nameof(CharacterHUD.Draw), AF, null, new[] { typeof(SpriteBatch), typeof(Character), typeof(Camera) }, null);
                if (mHudDraw != null)
                {
                    trackedCharHudDraw = mHudDraw;
                    charHudTranspilerApplied = false;
                    harmony.Patch(
                        mHudDraw,
                        prefix: new HarmonyMethod(typeof(ClientDrawCoreOpt), nameof(Pre_CharacterHUD_Draw)) { priority = Priority.Last },
                        transpiler: new HarmonyMethod(typeof(ClientDrawCoreOpt), nameof(Transpile_CharacterHUD_Draw)));
                    count++;
                }

                MethodInfo? mCharInvDrawOwn = typeof(CharacterInventory).GetMethod(nameof(CharacterInventory.DrawOwn), AF, null, new[] { typeof(SpriteBatch) }, null);
                if (mCharInvDrawOwn != null)
                {
                    trackedCharInvDrawOwn = mCharInvDrawOwn;
                    harmony.Patch(mCharInvDrawOwn, prefix: new HarmonyMethod(typeof(ClientDrawCoreOpt), nameof(Pre_CharacterInventory_DrawOwn)) { priority = Priority.Last });
                    count++;
                }

                MethodInfo? mInvDrawSlot = typeof(Inventory).GetMethod(
                    nameof(Inventory.DrawSlot),
                    AF,
                    null,
                    new[] { typeof(SpriteBatch), typeof(Inventory), typeof(VisualSlot), typeof(Item), typeof(int), typeof(bool), typeof(InvSlotType) },
                    null);
                if (mInvDrawSlot != null && healingIsOnCooldown != null && healingNormalizedCooldown != null)
                {
                    trackedInvDrawSlot = mInvDrawSlot;
                    harmony.Patch(mInvDrawSlot, prefix: new HarmonyMethod(typeof(ClientDrawCoreOpt), nameof(Pre_Inventory_DrawSlot)) { priority = Priority.Last });
                    count++;
                }
            }

            {
                MethodInfo? mCampDraw = typeof(CampaignMode).GetMethod("DrawGameModeSpecific", AF, null, new[] { typeof(SpriteBatch) }, null);
                if (mCampDraw != null)
                {
                    trackedCampaignDraw = mCampDraw;
                    harmony.Patch(mCampDraw, prefix: new HarmonyMethod(typeof(ClientDrawCoreOpt), nameof(Pre_CampaignMode_DrawGameModeSpecific)) { priority = Priority.Last });
                    count++;
                }
            }

            {
                MethodInfo? mGetStyle = typeof(GUIComponent).GetProperty(nameof(GUIComponent.Style), AF)?.GetGetMethod(true);
                if (mGetStyle != null)
                {
                    trackedGuiGetStyle = mGetStyle;
                    harmony.Patch(mGetStyle, prefix: new HarmonyMethod(typeof(ClientDrawCoreOpt), nameof(Pre_GUIComponent_get_Style)) { priority = Priority.Last });
                    count++;
                }

                MethodInfo? mFromHier = typeof(GUIComponentStyle).GetMethod(nameof(GUIComponentStyle.FromHierarchy), AF, null, new[] { typeof(IReadOnlyList<Identifier>) }, null);
                if (mFromHier != null)
                {
                    trackedFromHierarchy = mFromHier;
                    harmony.Patch(mFromHier, prefix: new HarmonyMethod(typeof(ClientDrawCoreOpt), nameof(Pre_GUIComponentStyle_FromHierarchy)) { priority = Priority.Last });
                    count++;
                }

                MethodInfo? mCompDraw = typeof(GUIComponent).GetMethod("Draw", AF, null, new[] { typeof(SpriteBatch) }, null);
                if (mCompDraw != null)
                {
                    trackedGuiCompDraw = mCompDraw;
                    harmony.Patch(mCompDraw, prefix: new HarmonyMethod(typeof(ClientDrawCoreOpt), nameof(Pre_GUIComponent_Draw)) { priority = Priority.Last });
                    count++;
                }
            }

            {
                MethodInfo? mGetSlider = typeof(GUIProgressBar).GetMethod(nameof(GUIProgressBar.GetSliderRect), AF, null, new[] { typeof(float) }, null);
                MethodInfo? mPbDraw = typeof(GUIProgressBar).GetMethod("Draw", AF, null, new[] { typeof(SpriteBatch) }, null);
                if (mGetSlider != null && mPbDraw != null)
                {
                    trackedPbGetSliderRect = mGetSlider;
                    trackedPbDraw = mPbDraw;
                    harmony.Patch(mGetSlider, prefix: new HarmonyMethod(typeof(ClientDrawCoreOpt), nameof(Pre_GUIProgressBar_GetSliderRect)) { priority = Priority.Last });
                    harmony.Patch(mPbDraw, prefix: new HarmonyMethod(typeof(ClientDrawCoreOpt), nameof(Pre_GUIProgressBar_Draw)) { priority = Priority.Last });
                    count += 2;
                }
            }

            {
                MethodInfo? mLbDraw = typeof(GUIListBox).GetMethod("Draw", AF, null, new[] { typeof(SpriteBatch) }, null);
                if (mLbDraw != null)
                {
                    trackedListBoxDraw = mLbDraw;
                    harmony.Patch(mLbDraw, prefix: new HarmonyMethod(typeof(ClientDrawCoreOpt), nameof(Pre_GUIListBox_Draw)) { priority = Priority.Last });
                    count++;
                }
            }

            {
                MethodInfo? mUpper = typeof(ScalableFont).GetMethod("ApplyUpperCase", AF, null, new[] { typeof(string), typeof(ForceUpperCase) }, null);
                MethodInfo? mGetGlyph = typeof(ScalableFont).GetMethod("GetGlyphData", AF, null, new[] { typeof(uint) }, null);
                MethodInfo? mMeasure = typeof(ScalableFont).GetMethod(nameof(ScalableFont.MeasureString), AF, null, new[] { typeof(string), typeof(bool) }, null);
                MethodInfo? mDrawSimple = typeof(ScalableFont).GetMethod(nameof(ScalableFont.DrawString), AF, null, new[] { typeof(SpriteBatch), typeof(string), typeof(Vector2), typeof(Color), typeof(ForceUpperCase), typeof(bool), typeof(Strikethrough?) }, null);
                if (mUpper != null && mGetGlyph != null && mMeasure != null && mDrawSimple != null)
                {
                    trackedFontUpper = mUpper;
                    trackedFontGetGlyph = mGetGlyph;
                    trackedFontMeasure = mMeasure;
                    trackedFontDrawSimple = mDrawSimple;
                    harmony.Patch(mUpper, prefix: new HarmonyMethod(typeof(ClientDrawCoreOpt), nameof(Pre_ScalableFont_ApplyUpperCase)) { priority = Priority.Last });
                    harmony.Patch(mGetGlyph, prefix: new HarmonyMethod(typeof(ClientDrawCoreOpt), nameof(Pre_ScalableFont_GetGlyphData)) { priority = Priority.Last });
                    harmony.Patch(mMeasure, prefix: new HarmonyMethod(typeof(ClientDrawCoreOpt), nameof(Pre_ScalableFont_MeasureString)) { priority = Priority.Last });
                    harmony.Patch(mDrawSimple, prefix: new HarmonyMethod(typeof(ClientDrawCoreOpt), nameof(Pre_ScalableFont_DrawStringSimple)) { priority = Priority.Last });
                    count += 4;
                }
            }

            {
                trackedLimbJointDraw = typeof(LimbJoint).GetMethod(nameof(LimbJoint.Draw), AF, null, new[] { typeof(SpriteBatch) }, null);

                MethodInfo? mDepth = typeof(Ragdoll).GetMethod(nameof(Ragdoll.GetDepthOffset), AF, null, Type.EmptyTypes, null);
                if (mDepth != null)
                {
                    trackedRagdollDepth = mDepth;
                    harmony.Patch(mDepth, prefix: new HarmonyMethod(typeof(ClientDrawCoreOpt), nameof(Pre_Ragdoll_GetDepthOffset)) { priority = Priority.Last });
                    count++;
                }

                MethodInfo? mRagDraw = typeof(Ragdoll).GetMethod(nameof(Ragdoll.Draw), AF, null, new[] { typeof(SpriteBatch), typeof(Camera), typeof(bool) }, null);
                if (mRagDraw != null)
                {
                    ragdollDrawTranspilerApplied = false;
                    harmony.Patch(mRagDraw, transpiler: new HarmonyMethod(typeof(ClientDrawCoreOpt), nameof(Transpile_Ragdoll_Draw)));
                    if (ragdollDrawTranspilerApplied) { count++; }
                }

                MethodInfo? mRagUpd = typeof(Ragdoll).GetMethod("UpdateProjSpecific", AF, null, new[] { typeof(float), typeof(Camera) }, null);
                if (mRagUpd != null)
                {
                    ragdollUpdateTranspilerApplied = false;
                    harmony.Patch(mRagUpd, transpiler: new HarmonyMethod(typeof(ClientDrawCoreOpt), nameof(Transpile_Ragdoll_UpdateProjSpecific)));
                    if (ragdollUpdateTranspilerApplied) { count++; }
                }
            }

            {
                MethodInfo? mActiveWearables = typeof(Limb).GetProperty(nameof(Limb.ActiveWearingItems), AF)?.GetGetMethod(true);
                if (mActiveWearables != null)
                {
                    trackedLimbActiveWearables = mActiveWearables;
                    harmony.Patch(mActiveWearables, prefix: new HarmonyMethod(typeof(ClientDrawCoreOpt), nameof(Pre_Limb_get_ActiveWearingItems)) { priority = Priority.Last });
                    count++;
                }

                MethodInfo? mLimbDraw = typeof(Limb).GetMethod(nameof(Limb.Draw), AF, null, new[] { typeof(SpriteBatch), typeof(Camera), typeof(Color?), typeof(bool) }, null);
                if (mLimbDraw != null)
                {
                    limbDrawTranspilerApplied = false;
                    LimbTintTranspilerApplied = false;
                    LimbDeformCacheTranspilerApplied = false;
                    LimbDrawBodyFreshApplied = false;
                    harmony.Patch(mLimbDraw, transpiler: new HarmonyMethod(typeof(ClientDrawCoreOpt), nameof(Transpile_Limb_Draw)));
                    if (limbDrawTranspilerApplied) { count++; }
                }

                physicsBodyDrawTranspiledCount = 0;
                PhysicsBodyDrawTranspilerApplied = false;
                MethodInfo? mBodyDrawSprite = typeof(PhysicsBody).GetMethod(
                    nameof(PhysicsBody.Draw),
                    AF,
                    null,
                    new[] { typeof(SpriteBatch), typeof(Sprite), typeof(Color), typeof(float?), typeof(float), typeof(bool), typeof(bool), typeof(Vector2?) },
                    null);
                MethodInfo? mBodyDrawDeform = typeof(PhysicsBody).GetMethod(
                    nameof(PhysicsBody.Draw),
                    AF,
                    null,
                    new[] { typeof(DeformableSprite), typeof(Camera), typeof(Vector2), typeof(Color), typeof(bool) },
                    null);
                if (mBodyDrawSprite != null)
                {
                    int before = physicsBodyDrawTranspiledCount;
                    harmony.Patch(mBodyDrawSprite, transpiler: new HarmonyMethod(typeof(ClientDrawCoreOpt), nameof(Transpile_PhysicsBody_Draw)));
                    if (physicsBodyDrawTranspiledCount > before) { count++; }
                }
                if (mBodyDrawDeform != null)
                {
                    int before = physicsBodyDrawTranspiledCount;
                    harmony.Patch(mBodyDrawDeform, transpiler: new HarmonyMethod(typeof(ClientDrawCoreOpt), nameof(Transpile_PhysicsBody_Draw)));
                    if (physicsBodyDrawTranspiledCount > before) { count++; }
                }
                PhysicsBodyDrawTranspilerApplied = physicsBodyDrawTranspiledCount >= 2;

                MethodInfo? mLimbDrawWearable = typeof(Limb).GetMethod("DrawWearable", AF, null, new[] { typeof(WearableSprite), typeof(float), typeof(SpriteBatch), typeof(Color), typeof(float), typeof(SpriteEffects) }, null);
                if (mLimbDrawWearable != null)
                {
                    limbDrawWearableTranspilerApplied = false;
                    harmony.Patch(mLimbDrawWearable, transpiler: new HarmonyMethod(typeof(ClientDrawCoreOpt), nameof(Transpile_Limb_DrawWearable)));
                    if (limbDrawWearableTranspilerApplied) { count++; }
                }

                MethodInfo? mLimbCalc = typeof(Limb).GetMethod("CalculateDrawParameters", AF, null, new[] { typeof(WearableSprite), typeof(float), typeof(Color), typeof(float) }, null);
                if (mLimbCalc != null)
                {
                    limbCalcDrawTranspilerApplied = false;
                    harmony.Patch(mLimbCalc, transpiler: new HarmonyMethod(typeof(ClientDrawCoreOpt), nameof(Transpile_Limb_CalculateDrawParameters)));
                    if (limbCalcDrawTranspilerApplied) { count++; }
                }
            }

            {
                MethodInfo? mDoorDraw = typeof(Door).GetMethod(nameof(Door.Draw), AF, null, new[] { typeof(SpriteBatch), typeof(bool), typeof(float), typeof(Color?) }, null);
                if (mDoorDraw != null)
                {
                    doorDrawTranspilerApplied = false;
                    harmony.Patch(mDoorDraw, transpiler: new HarmonyMethod(typeof(ClientDrawCoreOpt), nameof(Transpile_Door_Draw)));
                    if (doorDrawTranspilerApplied) { count++; }
                }
            }

            {
                MethodInfo? mDrawFg = typeof(CharacterInfo).GetMethod(nameof(CharacterInfo.DrawForeground), AF, null, new[] { typeof(SpriteBatch) }, null);
                if (mDrawFg != null)
                {
                    trackedCharInfoDrawFg = mDrawFg;
                    harmony.Patch(mDrawFg, prefix: new HarmonyMethod(typeof(ClientDrawCoreOpt), nameof(Pre_CharacterInfo_DrawForeground)) { priority = Priority.Last });
                    count++;
                }

                MethodInfo? mSetHead = typeof(CharacterInfo).GetMethod("SetHeadEffect", AF, null, new[] { typeof(SpriteBatch) }, null);
                MethodInfo? mSetAttach = typeof(CharacterInfo).GetMethod("SetAttachmentEffect", AF, null, new[] { typeof(SpriteBatch), typeof(WearableSprite) }, null);
                if (mSetHead != null && mSetAttach != null)
                {
                    trackedCharInfoSetHeadEff = mSetHead;
                    trackedCharInfoSetAttachEff = mSetAttach;
                    harmony.Patch(mSetHead, prefix: new HarmonyMethod(typeof(ClientDrawCoreOpt), nameof(Pre_CharacterInfo_SetHeadEffect)) { priority = Priority.Last });
                    harmony.Patch(mSetAttach, prefix: new HarmonyMethod(typeof(ClientDrawCoreOpt), nameof(Pre_CharacterInfo_SetAttachmentEffect)) { priority = Priority.Last });
                    count += 2;
                }

                MethodInfo? mDrawInd = typeof(GUI).GetMethod(
                    nameof(GUI.DrawIndicator),
                    AF,
                    null,
                    new[]
                    {
                        typeof(SpriteBatch), typeof(Vector2).MakeByRefType(), typeof(Camera),
                        typeof(Range<float>).MakeByRefType(), typeof(Sprite), typeof(Color).MakeByRefType(),
                        typeof(bool), typeof(float), typeof(float?), typeof(LocalizedString)
                    },
                    null);
                if (mDrawInd != null)
                {
                    GuiDrawIndicatorTranspilerApplied = false;
                    harmony.Patch(mDrawInd, transpiler: new HarmonyMethod(typeof(ClientDrawCoreOpt), nameof(Transpile_GUI_DrawIndicator)));
                    if (GuiDrawIndicatorTranspilerApplied) { count++; }
                }

                MethodInfo? mGetChildUd = typeof(GUIComponent).GetMethod(nameof(GUIComponent.GetChildByUserData), AF, null, new[] { typeof(object) }, null);
                MethodInfo? mFindPred = typeof(GUIComponent).GetMethod(nameof(GUIComponent.FindChild), AF, null, new[] { typeof(Func<GUIComponent, bool>), typeof(bool) }, null);
                MethodInfo? mFindObj = typeof(GUIComponent).GetMethod(nameof(GUIComponent.FindChild), AF, null, new[] { typeof(object), typeof(bool) }, null);
                if (mGetChildUd != null && mFindPred != null && mFindObj != null)
                {
                    trackedGuiGetChildByUserData = mGetChildUd;
                    trackedGuiFindChildPred = mFindPred;
                    trackedGuiFindChildObj = mFindObj;
                    harmony.Patch(mGetChildUd, prefix: new HarmonyMethod(typeof(ClientDrawCoreOpt), nameof(Pre_GUIComponent_GetChildByUserData)) { priority = Priority.Last });
                    harmony.Patch(mFindPred, prefix: new HarmonyMethod(typeof(ClientDrawCoreOpt), nameof(Pre_GUIComponent_FindChildPredicate)) { priority = Priority.Last });
                    harmony.Patch(mFindObj, prefix: new HarmonyMethod(typeof(ClientDrawCoreOpt), nameof(Pre_GUIComponent_FindChildUserData)) { priority = Priority.Last });
                    count += 3;
                }

                MethodInfo? mGetDeform = typeof(SpriteDeformation).GetMethod(
                    nameof(SpriteDeformation.GetDeformation),
                    AF,
                    null,
                    new[] { typeof(IEnumerable<SpriteDeformation>), typeof(Vector2), typeof(bool), typeof(bool) },
                    null);
                MethodInfo? mLoUpdDef = typeof(LevelObject).GetMethod("UpdateDeformations", AF, null, new[] { typeof(float) }, null);
                MethodInfo? mBcUpdDef = typeof(BackgroundCreature).GetMethod("UpdateDeformations", AF, null, new[] { typeof(float), typeof(bool) }, null);
                if (mGetDeform != null && mLoUpdDef != null && mBcUpdDef != null)
                {
                    trackedSpriteDefGetDeformation = mGetDeform;
                    trackedLevelObjUpdateDeform = mLoUpdDef;
                    trackedBgCreatureUpdateDeform = mBcUpdDef;
                    harmony.Patch(mGetDeform, prefix: new HarmonyMethod(typeof(ClientDrawCoreOpt), nameof(Pre_SpriteDeformation_GetDeformation)) { priority = Priority.Last });
                    harmony.Patch(mLoUpdDef, prefix: new HarmonyMethod(typeof(ClientDrawCoreOpt), nameof(Pre_LevelObject_UpdateDeformations)) { priority = Priority.Last });
                    harmony.Patch(mBcUpdDef, prefix: new HarmonyMethod(typeof(ClientDrawCoreOpt), nameof(Pre_BackgroundCreature_UpdateDeformations)) { priority = Priority.Last });
                    count += 3;
                }

                MethodInfo? mIcIndicator = typeof(ItemContainer).GetMethod(nameof(ItemContainer.GetContainedIndicatorState), AF, null, Type.EmptyTypes, null);
                if (mIcIndicator != null)
                {
                    trackedItemContainerIndicatorState = mIcIndicator;
                    harmony.Patch(mIcIndicator, prefix: new HarmonyMethod(typeof(ClientDrawCoreOpt), nameof(Pre_ItemContainer_GetContainedIndicatorState)) { priority = Priority.Last });
                    count++;
                }

                MethodInfo? mIcDrawContained = typeof(ItemContainer).GetMethod(
                    nameof(ItemContainer.DrawContainedItems),
                    AF,
                    null,
                    new[] { typeof(SpriteBatch), typeof(float), typeof(Color?) },
                    null);
                if (mIcDrawContained != null && itemContainerGetContainedCount != null)
                {
                    ItemContainerDrawTranspilerApplied = false;
                    harmony.Patch(mIcDrawContained, transpiler: new HarmonyMethod(typeof(ClientDrawCoreOpt), nameof(Transpile_ItemContainer_DrawContainedItems)));
                    if (ItemContainerDrawTranspilerApplied) { count++; }
                }

                Type[] drawCompSig = new[] { typeof(SpriteBatch), typeof(bool), typeof(float), typeof(Color?) };
                trackedRepairableDraw = typeof(Repairable).GetMethod(nameof(Repairable.Draw), AF, null, drawCompSig, null);
                trackedItemContainerDraw = typeof(ItemContainer).GetMethod(nameof(ItemContainer.Draw), AF, null, drawCompSig, null);
                trackedMotionSensorDraw = motionSensorType?.GetMethod("Draw", AF, null, drawCompSig, null);
                trackedWifiDraw = typeof(WifiComponent).GetMethod(nameof(WifiComponent.Draw), AF, null, drawCompSig, null);
                trackedTriggerDraw = typeof(TriggerComponent).GetMethod(nameof(TriggerComponent.Draw), AF, null, drawCompSig, null);

                MethodInfo? mItemDraw = typeof(Item).GetMethod(
                    nameof(Item.Draw),
                    AF,
                    null,
                    new[] { typeof(SpriteBatch), typeof(bool), typeof(bool), typeof(Color?), typeof(float?), typeof(float?) },
                    null);
                if (mItemDraw != null)
                {
                    ItemDrawTranspilerApplied = false;
                    ItemDrawLayerFastApplied = false;
                    ItemDrawDecoSkipApplied = false;
                    harmony.Patch(mItemDraw, transpiler: new HarmonyMethod(typeof(ClientDrawCoreOpt), nameof(Transpile_Item_Draw)));
                    if (ItemDrawTranspilerApplied) { count++; }
                }

                MethodInfo? mItemDrawDeco = typeof(Item).GetMethod(
                    nameof(Item.DrawDecorativeSprites),
                    AF,
                    null,
                    new[] { typeof(SpriteBatch), typeof(Vector2), typeof(bool), typeof(bool), typeof(float), typeof(float), typeof(Color?), typeof(float?) },
                    null);
                if (mItemDrawDeco != null)
                {
                    trackedItemDrawDecorative = mItemDrawDeco;
                    harmony.Patch(mItemDrawDeco, prefix: new HarmonyMethod(typeof(ClientDrawCoreOpt), nameof(Pre_Item_DrawDecorativeSprites)) { priority = Priority.Last });
                    count++;
                }

                MethodInfo? mLightOffset = typeof(LightComponent).GetMethod("GetLightOffset", AF, null, Type.EmptyTypes, null);
                if (mLightOffset != null)
                {
                    trackedLightGetOffset = mLightOffset;
                    harmony.Patch(mLightOffset, prefix: new HarmonyMethod(typeof(ClientDrawCoreOpt), nameof(Pre_LightComponent_GetLightOffset)) { priority = Priority.Last });
                    count++;
                }

                MethodInfo? mStructureDraw = typeof(Structure).GetMethod(
                    nameof(Structure.Draw),
                    AF,
                    null,
                    new[] { typeof(SpriteBatch), typeof(bool), typeof(bool), typeof(Effect) },
                    null);
                if (mStructureDraw != null)
                {
                    StructureDrawTranspilerApplied = false;
                    StructureDrawTrigFastApplied = false;
                    StructureDrawApplyRemoved = false;
                    harmony.Patch(mStructureDraw, transpiler: new HarmonyMethod(typeof(ClientDrawCoreOpt), nameof(Transpile_Structure_Draw)));
                    if (StructureDrawTranspilerApplied) { count++; }
                }

                MethodInfo? mWireDraw = typeof(Wire).GetMethod(
                    nameof(Wire.Draw),
                    AF,
                    null,
                    new[] { typeof(SpriteBatch), typeof(bool), typeof(Vector2), typeof(float), typeof(Color?) },
                    null);
                if (mWireDraw != null)
                {
                    WireDrawTranspilerApplied = false;
                    harmony.Patch(mWireDraw, transpiler: new HarmonyMethod(typeof(ClientDrawCoreOpt), nameof(Transpile_Wire_Draw)));
                    if (WireDrawTranspilerApplied) { count++; }
                }
            }
#endif
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.LogWarning($"ClientDrawCoreOpt bind failed: {ex.Message}");
        }

        RefreshExternalPatchSafety();
        patchedCount = count;
        patched = count > 0;
    }

    public void OnUnpatched()
    {
        patched = false;
        patchedCount = 0;

        canFastTextCategories = false;
        trackedGetSpecialCats = null;
        charCategoryBlockLut = null;

#if CLIENT
        if (perfStates != null)
        {
            foreach (KeyValuePair<PerformanceCounter, PerfCounterState> kv in perfStates)
            {
                PerformanceCounter pc = kv.Key;
                PerfCounterState st = kv.Value;
                try
                {
                    lock (PerfMutex(pc))
                    {
                        Dictionary<string, Queue<long>> queues = PerfElapsedTicks(pc);
                        Dictionary<string, long> avgs = PerfAvgTicks(pc);
                        foreach (PerfRingEntry entry in st.Entries.Values)
                        {
                            if (!queues.TryGetValue(entry.Key, out Queue<long>? q) || q == null)
                            {
                                q = new Queue<long>(PerformanceCounter.MaximumSamples);
                                queues[entry.Key] = q;
                            }
                            else
                            {
                                q.Clear();
                            }

                            if (entry.Count < PerformanceCounter.MaximumSamples)
                            {
                                for (int i = 0; i < entry.Count; i++)
                                {
                                    q.Enqueue(entry.Samples[i]);
                                }
                            }
                            else
                            {
                                int h = entry.Head;
                                for (int i = 0; i < PerformanceCounter.MaximumSamples; i++)
                                {
                                    int idx = h + i;
                                    if (idx >= PerformanceCounter.MaximumSamples) { idx -= PerformanceCounter.MaximumSamples; }
                                    q.Enqueue(entry.Samples[idx]);
                                }
                            }

                            if (entry.HasAverage)
                            {
                                avgs[entry.Key] = entry.AvgTicks;
                            }
                        }
                    }
                }
                catch { }
            }
            perfStates.Clear();
            perfStates = null;
        }
        lastPerfCounter = null;
        lastPerfState = null;

        charFrontCaches?.Clear();
        charFrontCaches = null;
        campaignDrawCaches?.Clear();
        campaignDrawCaches = null;
        guiStyleCaches?.Clear();
        guiStyleCaches = null;
        fontAsciiCaches?.Clear();
        fontAsciiCaches = null;
        charInfoTintBoxCaches?.Clear();
        charInfoTintBoxCaches = null;
        limbDeformCaches?.Clear();
        limbDeformCaches = null;
        tintParamsIntern.Clear();
        huskParamsIntern = null;
        huskParamsWhiteTex = null;
        ResetWalletCache();
        itemContainerGetContainedCount = null;
        positionalDeformationType = null;
        customDeformationType = null;
        motionSensorType = null;
        levelObjUpdatePositionalDeformation = null;

        campaignBubbleIds = null;
        campaignIconIds = null;
        petIconIds = null;
        componentStylesRawDict = null;
        getStyleSelectorBase = null;
        getStyleSelectorOverrides = null;
        pvpModeType = null;
        salvageMissionType = null;
        sprayerType = null;
        tutorialModeType = null;
        salvageAnyTargetNeedsRetrieve = null;
        objectiveManagerAllCompleted = null;
        getCharGuiMessagesCount = null;
        healingIsOnCooldown = null;
        healingNormalizedCooldown = null;
        pluginDataIsCacheInvalidated = null;
        pluginDataGetCachedDelegatesObj = null;
        pluginDataGetBgHooks = null;
        pluginDataGetFgHooks = null;
        drawInteractionLabels = null;
        lastPluginCachedDelegatesRef = null;
        cachedDrawSlotBgHooks = Array.Empty<PluginDrawSlotBackgroundDelegate>();
        cachedDrawSlotFgHooks = Array.Empty<PluginDrawSlotForegroundDelegate>();
        InvalidateNamedStyleCache();

        canFastPerfCounter = false;
        canFastCharDrawFront = false;
        canFastCharDrawGuiMessages = false;
        canFastCharHudDraw = false;
        canFastCharInvDrawOwn = false;
        canFastInvDrawSlot = false;
        canFastCampaignDraw = false;
        canFastGuiStyle = false;
        canFastFromHierarchy = false;
        canFastGuiCompDraw = false;
        canFastProgressBar = false;
        canFastListBoxDraw = false;
        canFastScalableFont = false;
        canFastRagdollDepth = false;
        canSkipEmptyLimbJointDraw = false;
        canFastLimbWearables = false;
        canFastCharInfoDrawFg = false;
        canFastCharInfoTintEffects = false;
        canFastGuiChildLookup = false;
        canFastSpriteDeformation = false;
        canFastItemContainerIndicator = false;
        canFastItemDrawDecorative = false;
        canFastLightOffset = false;
        canSkipRepairableDraw = false;
        canSkipItemContainerDraw = false;
        canSkipMotionSensorDraw = false;
        canSkipWifiDraw = false;
        canSkipTriggerDraw = false;

        trackedPerfAdd = null;
        trackedPerfGetAvg = null;
        trackedCharDrawFront = null;
        trackedCharDrawGuiMessages = null;
        trackedCharHudDraw = null;
        trackedCharInvDrawOwn = null;
        trackedInvDrawSlot = null;
        ndyFilterDisabledNames = null;
        ndyFilterHealthBar = null;
        trackedCampaignDraw = null;
        trackedGuiGetStyle = null;
        trackedFromHierarchy = null;
        trackedGuiCompDraw = null;
        trackedPbGetSliderRect = null;
        trackedPbDraw = null;
        trackedListBoxDraw = null;
        trackedFontUpper = null;
        trackedFontGetGlyph = null;
        trackedFontMeasure = null;
        trackedFontDrawSimple = null;
        trackedRagdollDepth = null;
        trackedLimbJointDraw = null;
        trackedLimbActiveWearables = null;
        trackedCharInfoDrawFg = null;
        trackedCharInfoSetHeadEff = null;
        trackedCharInfoSetAttachEff = null;
        trackedGuiGetChildByUserData = null;
        trackedGuiFindChildPred = null;
        trackedGuiFindChildObj = null;
        trackedSpriteDefGetDeformation = null;
        trackedLevelObjUpdateDeform = null;
        trackedBgCreatureUpdateDeform = null;
        trackedItemContainerIndicatorState = null;
        trackedItemDrawDecorative = null;
        trackedLightGetOffset = null;
        trackedRepairableDraw = null;
        trackedItemContainerDraw = null;
        trackedMotionSensorDraw = null;
        trackedWifiDraw = null;
        trackedTriggerDraw = null;

        charHudTranspilerApplied = false;
        ragdollDrawTranspilerApplied = false;
        ragdollUpdateTranspilerApplied = false;
        limbDrawTranspilerApplied = false;
        LimbTintTranspilerApplied = false;
        LimbDeformCacheTranspilerApplied = false;
        LimbDrawBodyFreshApplied = false;
        PhysicsBodyDrawTranspilerApplied = false;
        physicsBodyDrawTranspiledCount = 0;
        inDrawMapCharactersBodyFresh = false;
        freshDrawPosBody = null;
        limbDrawWearableTranspilerApplied = false;
        limbCalcDrawTranspilerApplied = false;
        doorDrawTranspilerApplied = false;
        GuiDrawIndicatorTranspilerApplied = false;
        ItemContainerDrawTranspilerApplied = false;
        ItemDrawTranspilerApplied = false;
        ItemDrawLayerFastApplied = false;
        ItemDrawDecoSkipApplied = false;
        StructureDrawTranspilerApplied = false;
        StructureDrawTrigFastApplied = false;
        StructureDrawApplyRemoved = false;
        WireDrawTranspilerApplied = false;
#endif
    }

    public void ResetCounters()
    {
        FastTextCategoryHits = 0;
        FastTextAsciiExits = 0;
#if CLIENT
        FastPerfCalls = 0;
        CulledCharDrawFronts = 0;
        CachedCharNameHits = 0;
        SkippedPbScissorFlushes = 0;
        SkippedLbScissorFlushes = 0;
        FastGuiCompDraws = 0;
        FastFontAsciiCalls = 0;
        FastRagdollDepthExits = 0;
        FastLimbWearableHits = 0;
        FastCharHudDraws = 0;
        FastCharInvDraws = 0;
        FastInvSlotDraws = 0;
        SkippedEmptyCharGuiMessages = 0;
        ZeroBoxLimbTintCalls = 0;
        FastGuiChildLookups = 0;
        ReusedDeformBuffers = 0;
        CachedLimbDeformHits = 0;
        SkippedDrawableComponents = 0;
        SkippedRedundantBodyUpdates = 0;
#endif
    }

    public void OnRoundBoundary()
    {
        if (patched)
        {
            RefreshExternalPatchSafety();
        }
#if CLIENT
        charFrontCaches?.Clear();
        campaignDrawCaches?.Clear();
        guiStyleCaches?.Clear();
        fontAsciiCaches?.Clear();
        charInfoTintBoxCaches?.Clear();
        limbDeformCaches?.Clear();
        tintParamsIntern.Clear();
        huskParamsIntern = null;
        huskParamsWhiteTex = null;
        ResetWalletCache();
        InvalidateNamedStyleCache();
        lastPluginCachedDelegatesRef = null;
        cachedDrawSlotBgHooks = Array.Empty<PluginDrawSlotBackgroundDelegate>();
        cachedDrawSlotFgHooks = Array.Empty<PluginDrawSlotForegroundDelegate>();
        inDrawMapCharactersBodyFresh = false;
        freshDrawPosBody = null;
#endif
    }

    public string GetSummary()
    {
#if CLIENT
        return $"txt={FastTextCategoryHits:N0} (ascii={FastTextAsciiExits:N0}), perf={FastPerfCalls:N0}, charCull={CulledCharDrawFronts:N0}, charName={CachedCharNameHits:N0}, guiMsgSkip={SkippedEmptyCharGuiMessages:N0}, hud={FastCharHudDraws:N0}, inv={FastCharInvDraws:N0}, slot={FastInvSlotDraws:N0}, limbTint={ZeroBoxLimbTintCalls:N0}, guiChild={FastGuiChildLookups:N0}, defReuse={ReusedDeformBuffers:N0}, limbDef={CachedLimbDeformHits:N0}, skipComp={SkippedDrawableComponents:N0}, skipBodyPos={SkippedRedundantBodyUpdates:N0}, pbScissor={SkippedPbScissorFlushes:N0}, lbScissor={SkippedLbScissorFlushes:N0}, guiDraw={FastGuiCompDraws:N0}, fontAscii={FastFontAsciiCalls:N0}, ragDepth={FastRagdollDepthExits:N0}, wear={FastLimbWearableHits:N0}";
#else
        return $"txt={FastTextCategoryHits:N0} (ascii={FastTextAsciiExits:N0})";
#endif
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    internal static TextManager.SpeciallyHandledCharCategory ClassifyTextFast(string? text, byte[] lut)
    {
        if (string.IsNullOrEmpty(text))
        {
            return TextManager.SpeciallyHandledCharCategory.None;
        }

        int len = text.Length;
        int i = 0;
        ref char start = ref MemoryMarshal.GetReference(text.AsSpan());

        if (Vector256.IsHardwareAccelerated && len >= 16)
        {
            Vector256<ushort> highMask = Vector256.Create((ushort)0xFC00);
            int lastVec = len - 16;
            for (; i < lastVec; i += 16)
            {
                Vector256<ushort> v = Vector256.LoadUnsafe(ref Unsafe.As<char, ushort>(ref Unsafe.Add(ref start, i)));
                if ((v & highMask) != Vector256<ushort>.Zero)
                {
                    goto ClassifyNonAscii;
                }
            }
            Vector256<ushort> tail = Vector256.LoadUnsafe(ref Unsafe.As<char, ushort>(ref Unsafe.Add(ref start, lastVec)));
            if ((tail & highMask) != Vector256<ushort>.Zero)
            {
                i = lastVec;
                goto ClassifyNonAscii;
            }
            FastTextAsciiExits++;
            return TextManager.SpeciallyHandledCharCategory.None;
        }

        if (Vector128.IsHardwareAccelerated && len >= 8)
        {
            Vector128<ushort> highMask = Vector128.Create((ushort)0xFC00);
            int lastVec = len - 8;
            for (; i < lastVec; i += 8)
            {
                Vector128<ushort> v = Vector128.LoadUnsafe(ref Unsafe.As<char, ushort>(ref Unsafe.Add(ref start, i)));
                if ((v & highMask) != Vector128<ushort>.Zero)
                {
                    goto ClassifyNonAscii;
                }
            }
            Vector128<ushort> tail = Vector128.LoadUnsafe(ref Unsafe.As<char, ushort>(ref Unsafe.Add(ref start, lastVec)));
            if ((tail & highMask) != Vector128<ushort>.Zero)
            {
                i = lastVec;
                goto ClassifyNonAscii;
            }
            FastTextAsciiExits++;
            return TextManager.SpeciallyHandledCharCategory.None;
        }

        for (; i < len; i++)
        {
            if (Unsafe.Add(ref start, i) >= 0x0400)
            {
                goto ClassifyNonAscii;
            }
        }

        FastTextAsciiExits++;
        return TextManager.SpeciallyHandledCharCategory.None;

    ClassifyNonAscii:
        int result = 0;
        for (; i < len; i++)
        {
            char c = Unsafe.Add(ref start, i);
            if (c >= 0x0400)
            {
                result |= lut[c >> 4];
                if (result == 7) { break; }
            }
        }
        return (TextManager.SpeciallyHandledCharCategory)result;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static bool Pre_TextManager_GetSpeciallyHandledCategories(
        string text,
        ref TextManager.SpeciallyHandledCharCategory __result,
        bool __runOriginal)
    {
        if (!__runOriginal || !canFastTextCategories) { return true; }
        byte[]? lut = charCategoryBlockLut;
        if (lut == null) { return true; }

        FastTextCategoryHits++;
        __result = ClassifyTextFast(text, lut);
        return false;
    }

#if CLIENT
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static PerfCounterState? GetPerfState(PerformanceCounter pc, bool create)
    {
        if (ReferenceEquals(pc, lastPerfCounter))
        {
            return lastPerfState;
        }
        ConditionalWeakTable<PerformanceCounter, PerfCounterState>? table = perfStates;
        if (table == null) { return null; }

        PerfCounterState? state;
        if (create)
        {
            state = table.GetOrCreateValue(pc);
        }
        else if (!table.TryGetValue(pc, out state))
        {
            return null;
        }
        lastPerfCounter = pc;
        lastPerfState = state;
        return state;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static bool Pre_PerformanceCounter_AddElapsedTicks(
        PerformanceCounter __instance,
        string identifier,
        long ticks,
        bool __runOriginal)
    {
        if (!__runOriginal || !canFastPerfCounter || identifier == null) { return true; }
        PerfCounterState? state = GetPerfState(__instance, create: true);
        if (state == null) { return true; }

        FastPerfCalls++;
        int slotIdx = (RuntimeHelpers.GetHashCode(identifier) >> 4) & PerfCounterState.FastSlotMask;

        lock (PerfMutex(__instance))
        {
            PerfRingEntry? entry = state.FastSlots[slotIdx];
            if (entry == null || !ReferenceEquals(entry.Key, identifier))
            {
                entry = state.GetOrCreate(__instance, identifier, slotIdx);
            }

            if (entry.Count < PerformanceCounter.MaximumSamples)
            {
                entry.Samples[entry.Count] = ticks;
                entry.Count++;
                entry.Sum += ticks;
            }
            else
            {
                int h = entry.Head;
                long oldest = entry.Samples[h];
                entry.Samples[h] = ticks;
                h++;
                entry.Head = h == PerformanceCounter.MaximumSamples ? 0 : h;
                long newSum = entry.Sum + ticks - oldest;
                entry.Sum = newSum;
                long avg = (long)((double)newSum / PerformanceCounter.MaximumSamples);
                entry.AvgTicks = avg;
                if (!entry.HasAverage)
                {
                    entry.HasAverage = true;
                    // Populate key once in avgTicksPerFrame so GetSavedIdentifiers includes it immediately.
                    PerfAvgTicks(__instance)[identifier] = avg;
                }
            }
        }

        return false;
    }

    private static bool Pre_PerformanceCounter_GetAverageElapsedMillisecs(
        PerformanceCounter __instance,
        string identifier,
        ref float __result,
        bool __runOriginal)
    {
        if (!__runOriginal || !canFastPerfCounter || identifier == null) { return true; }
        PerfCounterState? state = GetPerfState(__instance, create: false);
        if (state == null) { return true; }

        long ticksPerFrame = 0;
        bool found;
        lock (PerfMutex(__instance))
        {
            if (state.Entries.TryGetValue(identifier, out PerfRingEntry? entry))
            {
                ticksPerFrame = entry.HasAverage ? entry.AvgTicks : 0;
                found = true;
            }
            else
            {
                found = false;
            }
        }

        if (!found) { return true; }
        __result = ticksPerFrame * 1000.0f / Stopwatch.Frequency;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Identifier GetCampaignBubbleId(CampaignMode.InteractionType interactionType)
    {
        Identifier[]? table = campaignBubbleIds;
        int idx = (int)interactionType;
        if (table != null && (uint)idx < (uint)table.Length)
        {
            return table[idx];
        }
        return ("CampaignInteractionBubble." + interactionType).ToIdentifier();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Identifier GetCampaignInteractionIconId(CampaignMode.InteractionType interactionType)
    {
        Identifier[]? table = campaignIconIds;
        int idx = (int)interactionType;
        if (table != null && (uint)idx < (uint)table.Length)
        {
            return table[idx];
        }
        return ("CampaignInteractionIcon." + interactionType).ToIdentifier();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Identifier GetPetIconId(PetBehavior.StatusIndicatorType status)
    {
        Identifier[]? table = petIconIds;
        int idx = (int)status;
        if (table != null && (uint)idx < (uint)table.Length)
        {
            return table[idx];
        }
        return ("PetIcon." + status).ToIdentifier();
    }

    private static bool Pre_Character_DrawFront(
        Character __instance,
        SpriteBatch spriteBatch,
        Camera cam,
        bool __runOriginal)
    {
        if (!__runOriginal || !canFastCharDrawFront) { return true; }

        if (!__instance.Enabled || __instance.InvisibleTimer > 0.0f || (__instance.AnimController?.SimplePhysicsEnabled ?? true))
        {
            return false;
        }

        bool debugDraw = GameMain.DebugDraw;
        if (debugDraw)
        {
            __instance.AnimController.DebugDraw(spriteBatch);
        }

        if (GUI.DisableHUD) { return false; }

        Character? controlled = Character.Controlled;

        // Note: Boss health bars are drawn by CharacterHUD.HUDFrame (screen-space), never inside Character.DrawFront.
        if (!debugDraw && __instance != controlled)
        {
            float invZoomClamped = 1.0f / Math.Max(cam.Zoom, 0.25f);
            float margin = CharDrawFrontBaseMargin + CharDrawFrontZoomMargin * invZoomClamped;
            if (ClientDrawMapAndHudCacheOpt.IsPointOutsideFrustumYUp(__instance.DrawPosition, cam.WorldView, margin))
            {
                CulledCharDrawFronts++;
                return false;
            }
        }

        GameMode? activeGameMode = GameMain.GameSession?.GameMode;
        bool isPvPMode = activeGameMode != null && pvpModeType != null && pvpModeType.IsInstanceOfType(activeGameMode);

        if (controlled != null &&
            controlled != __instance &&
            __instance.Submarine != null &&
            controlled.Submarine == __instance.Submarine &&
            GameSettings.CurrentConfig.Graphics.LosMode != LosMode.None &&
            !isPvPMode)
        {
            float yPos = controlled.AnimController.FloorY - 1.5f;
            if (controlled.AnimController.Stairs != null)
            {
                yPos = controlled.AnimController.Stairs.SimPosition.Y - controlled.AnimController.Stairs.RectHeight * 0.5f;
            }
            if (__instance.AnimController.FloorY < yPos) { return false; }
        }

        ref float hudInfoHeight = ref CharHudInfoHeight(__instance);
        Vector2 drawPos = __instance.DrawPosition;
        Vector2 pos = drawPos;
        pos.Y += hudInfoHeight;

        const float defaultHudInfoHeight = 78.0f;
        const float paddingBelowCeiling = 30.0f;
        Hull? currentHull = __instance.CurrentHull;
        if (currentHull != null && drawPos.Y + defaultHudInfoHeight > currentHull.WorldRect.Y - paddingBelowCeiling)
        {
            float lowerAmount = (drawPos.Y + defaultHudInfoHeight) - (currentHull.WorldRect.Y - paddingBelowCeiling);
            hudInfoHeight = MathHelper.Lerp(hudInfoHeight, defaultHudInfoHeight - lowerAmount, 0.1f);
            hudInfoHeight = Math.Max(hudInfoHeight, 20.0f);
        }
        else
        {
            hudInfoHeight = MathHelper.Lerp(hudInfoHeight, defaultHudInfoHeight, 0.1f);
        }

        pos.Y = -pos.Y;

        if (__instance == controlled)
        {
            if (Character.DebugDrawInteract)
            {
                Vector2 cursorPos = cam.ScreenToWorld(PlayerInput.MousePosition);
                cursorPos.Y = -cursorPos.Y;
                List<Item> atCursor = CharDebugAtCursor(__instance);
                for (int i = 0; i < atCursor.Count; i++)
                {
                    Item item = atCursor[i];
                    GUI.DrawLine(spriteBatch, cursorPos, new Vector2(item.DrawPosition.X, -item.DrawPosition.Y), Color.LightGreen, width: 4);
                }
                List<Item> inRange = CharDebugInRange(__instance);
                for (int i = 0; i < inRange.Count; i++)
                {
                    Item item = inRange[i];
                    GUI.DrawLine(spriteBatch, new Vector2(drawPos.X, -drawPos.Y), new Vector2(item.DrawPosition.X, -item.DrawPosition.Y), Color.White * 0.1f, width: 4);
                }
                List<(Item item, float dist)> nearCursor = CharDebugNearCursor(__instance);
                for (int i = 0; i < nearCursor.Count; i++)
                {
                    (Item item, float dist) = nearCursor[i];
                    GUI.DrawLine(spriteBatch, cursorPos, new Vector2(item.DrawPosition.X, -item.DrawPosition.Y), ToolBox.GradientLerp(dist, GUIStyle.Red, GUIStyle.Orange, GUIStyle.Green), width: 2);
                }
            }
        }
        else
        {
            const float hoverRange = 300.0f;
            const float fadeOutRange = 200.0f;
            float cursorDist = Vector2.Distance(__instance.WorldPosition, cam.ScreenToWorld(PlayerInput.MousePosition));
            CampaignMode.InteractionType interactionType = __instance.CampaignInteractionType;
            float hudInfoAlpha =
                interactionType == CampaignMode.InteractionType.None ?
                MathHelper.Clamp(1.0f - (cursorDist - (hoverRange - fadeOutRange)) / fadeOutRange, 0.2f, 1.0f) :
                1.0f;
            float nameTextAlpha = isPvPMode ? 1.0f : hudInfoAlpha;

            bool hudInfoVisible = CharHudInfoVisible(__instance);
            bool disableCharacterNames = GUI.DisableCharacterNames;
            if (ndyFilterDisabledNames != null)
            {
                disableCharacterNames = ndyFilterDisabledNames(disableCharacterNames);
            }
            if (!disableCharacterNames && hudInfoVisible &&
                (controlled == null || __instance != controlled.FocusedCharacter || __instance.IsPet) && cam.Zoom > 0.4f)
            {
                CharacterInfo? info = CharInfoField(__instance);
                if (info != null)
                {
                    string displayName = info.DisplayName;
                    bool isDisguised = controlled == null && displayName != info.Name;
                    string? titleVal = (!isDisguised && info.Title != null && __instance.TeamID != CharacterTeamType.Team1) ? info.Title.Value : null;
                    int langVer = TextManager.LanguageVersion;
                    ScalableFont? baseFont = GUIStyle.Font.Value;
                    uint baseFontSize = baseFont?.Size ?? 0;

                    CharFrontCache? cache = charFrontCaches?.GetOrCreateValue(__instance);
                    string formattedName;
                    Vector2 nameSize;
                    ScalableFont? resolvedFont;

                    if (cache != null &&
                        cache.LanguageVersion == langVer &&
                        cache.IsDisguised == isDisguised &&
                        ReferenceEquals(cache.BaseFont, baseFont) &&
                        cache.BaseFontSize == baseFontSize &&
                        (ReferenceEquals(cache.DisplayName, displayName) || string.Equals(cache.DisplayName, displayName, StringComparison.Ordinal)) &&
                        (ReferenceEquals(cache.Title, titleVal) || string.Equals(cache.Title, titleVal, StringComparison.Ordinal)) &&
                        (cache.ResolvedFont == null || cache.ResolvedFont.Size == cache.ResolvedFontSize))
                    {
                        formattedName = cache.FormattedName;
                        nameSize = cache.MeasuredSize;
                        resolvedFont = cache.ResolvedFont;
                        CachedCharNameHits++;
                    }
                    else
                    {
                        if (isDisguised)
                        {
                            formattedName = displayName + " " + TextManager.Get("Disguised").Value;
                        }
                        else if (titleVal != null)
                        {
                            formattedName = displayName + "\n" + titleVal;
                        }
                        else
                        {
                            formattedName = displayName;
                        }

                        resolvedFont = GUIStyle.Font.GetFontForStr(formattedName);
                        nameSize = resolvedFont != null ? resolvedFont.MeasureString(formattedName, removeExtraSpacing: false) : Vector2.Zero;

                        if (cache != null)
                        {
                            cache.DisplayName = displayName;
                            cache.IsDisguised = isDisguised;
                            cache.Title = titleVal;
                            cache.LanguageVersion = langVer;
                            cache.BaseFont = baseFont;
                            cache.BaseFontSize = baseFontSize;
                            cache.ResolvedFont = resolvedFont;
                            cache.ResolvedFontSize = resolvedFont?.Size ?? 0;
                            cache.FormattedName = formattedName;
                            cache.MeasuredSize = nameSize;
                        }
                    }

                    float invZoom = 1.0f / cam.Zoom;
                    Vector2 namePos = new Vector2(pos.X, pos.Y - 5.0f - (5.0f * invZoom)) - nameSize * (0.5f * invZoom);
                    Color nameColor = __instance.GetNameColor();

                    Rectangle worldView = cam.WorldView;
                    Vector2 screenSize = new Vector2(GameMain.GraphicsWidth, GameMain.GraphicsHeight);
                    Vector2 viewportSize = new Vector2(worldView.Width, worldView.Height);
                    namePos.X -= worldView.X;
                    namePos.Y += worldView.Y;
                    namePos *= screenSize / viewportSize;
                    namePos.X = MathF.Floor(namePos.X);
                    namePos.Y = MathF.Floor(namePos.Y);
                    namePos *= viewportSize / screenSize;
                    namePos.X += worldView.X;
                    namePos.Y -= worldView.Y;

                    if (interactionType != CampaignMode.InteractionType.None && __instance.AllowCustomInteract)
                    {
                        GUIComponentStyle? iconStyle = GUIStyle.GetComponentStyle(GetCampaignBubbleId(interactionType));
                        if (iconStyle != null)
                        {
                            Vector2 headPos = __instance.AnimController.GetLimb(LimbType.Head)?.body?.DrawPosition ?? drawPos + Vector2.UnitY * 100.0f;
                            Vector2 iconPos = new Vector2(headPos.X, -headPos.Y);
                            nameColor = iconStyle.Color;
                            if (iconStyle.Sprites.TryGetValue(GUIComponent.ComponentState.None, out List<UISprite>? sprites) && sprites.Count > 0)
                            {
                                UISprite icon = sprites[0];
                                float iconScale = (30.0f / icon.Sprite.size.X * invZoom) * GUI.Scale;
                                icon.Sprite.Draw(spriteBatch, iconPos + new Vector2(-35.0f, -25.0f), iconStyle.Color * hudInfoAlpha, scale: iconScale);
                            }
                        }
                    }

                    if (resolvedFont != null)
                    {
                        Vector2 scaleVec = new Vector2(invZoom);
                        resolvedFont.DrawString(spriteBatch, formattedName, namePos + scaleVec, Color.Black, 0.0f, Vector2.Zero, scaleVec, SpriteEffects.None, 0.001f);
                        resolvedFont.DrawString(spriteBatch, formattedName, namePos, nameColor * nameTextAlpha, 0.0f, Vector2.Zero, scaleVec, SpriteEffects.None, 0.0f);
                        if (debugDraw)
                        {
                            GUIStyle.Font.DrawString(spriteBatch, __instance.ID.ToString(), namePos - new Vector2(0.0f, 20.0f), Color.White);
                        }
                    }
                }

                PetBehavior? petBehavior = (__instance.AIController as EnemyAIController)?.PetBehavior;
                if (petBehavior != null && !__instance.IsDead && !__instance.IsUnconscious)
                {
                    PetBehavior.StatusIndicatorType petStatus = petBehavior.GetCurrentStatusIndicatorType();
                    if (petStatus != PetBehavior.StatusIndicatorType.None)
                    {
                        GUIComponentStyle? iconStyle = GUIStyle.GetComponentStyle(GetPetIconId(petStatus));
                        if (iconStyle != null && iconStyle.Sprites.TryGetValue(GUIComponent.ComponentState.None, out List<UISprite>? sprites) && sprites.Count > 0)
                        {
                            Vector2 headPos = __instance.AnimController.GetLimb(LimbType.Head)?.body?.DrawPosition ?? drawPos + Vector2.UnitY * 100.0f;
                            Vector2 iconPos = new Vector2(headPos.X, -headPos.Y);
                            UISprite icon = sprites[0];
                            float iconScale = 30.0f / icon.Sprite.size.X / cam.Zoom;
                            icon.Sprite.Draw(spriteBatch, iconPos + new Vector2(-35.0f, -25.0f), iconStyle.Color * hudInfoAlpha, scale: iconScale);
                        }
                    }
                }
            }

            if (__instance.IsDead) { return false; }

            EnemyHealthBarMode healthBarMode = GameMain.NetworkMember?.ServerSettings.ShowEnemyHealthBars ?? GameSettings.CurrentConfig.ShowEnemyHealthBars;
            if (healthBarMode != EnemyHealthBarMode.ShowAll)
            {
                if (controlled == null)
                {
                    if (!__instance.IsOnPlayerTeam) { return false; }
                }
                else
                {
                    if (!HumanAIController.IsFriendly(controlled, __instance) ||
                        (__instance.AIController is HumanAIController humanAi &&
                         humanAi.ObjectiveManager.CurrentObjective is AIObjectiveCombat combatObjective &&
                         HumanAIController.IsFriendly(controlled, combatObjective.Enemy)))
                    {
                        return false;
                    }
                }
            }

            bool showHealthBar = __instance.Params.ShowHealthBar;
            if (ndyFilterHealthBar != null)
            {
                showHealthBar = ndyFilterHealthBar(showHealthBar);
            }
            if (showHealthBar && __instance.CharacterHealth.DisplayedVitality < __instance.MaxVitality * 0.98f &&
                hudInfoVisible && __instance.AIState != AIState.PlayDead && __instance.AIState != AIState.Hiding)
            {
                hudInfoAlpha = Math.Max(hudInfoAlpha, Math.Min(__instance.CharacterHealth.DamageOverlayTimer, 1.0f));
                Vector2 healthBarPos = new Vector2(pos.X - 50, -pos.Y);
                float vitalityRatio = __instance.CharacterHealth.DisplayedVitality / __instance.MaxVitality;
                GUI.DrawProgressBar(spriteBatch, healthBarPos, new Vector2(100.0f, 15.0f),
                    vitalityRatio,
                    Color.Lerp(GUIStyle.Red, GUIStyle.Green, vitalityRatio) * 0.8f * hudInfoAlpha,
                    new Color(0.5f, 0.57f, 0.6f, 1.0f) * hudInfoAlpha);
            }
        }

        SpeechBubble? textlessSpeechBubble = CharTextlessSpeechBubble(__instance);
        if (textlessSpeechBubble != null)
        {
            Vector2 iconPos = pos - Vector2.UnitY * 5;
            float lifeAlpha = Math.Min(textlessSpeechBubble.LifeTime, 1.0f);
            GUIStyle.SpeechBubbleIcon.Value?.Sprite.Draw(spriteBatch, iconPos, textlessSpeechBubble.Color * lifeAlpha, 0.0f, lifeAlpha);
        }

        return false;
    }

    private static bool Pre_Character_DrawGUIMessages(Character __instance, bool __runOriginal)
    {
        if (!__runOriginal || !canFastCharDrawGuiMessages || __instance == null || getCharGuiMessagesCount == null)
        {
            return true;
        }
        if (getCharGuiMessagesCount(__instance) == 0)
        {
            SkippedEmptyCharGuiMessages++;
            return false;
        }
        return true;
    }

    private static void InvalidateNamedStyleCache()
    {
        cachedNamedStyleOverrideFile = null;
        cachedContainedDefaultStyle = null;
        cachedContainedDefaultStyleValid = false;
        cachedInnerGlowSmallStyle = null;
        cachedInnerGlowSmallStyleValid = false;
        cachedLockIconStyle = null;
        cachedLockIconStyleValid = false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static GUIComponentStyle? GetCachedNamedStyle(Identifier id, ref GUIComponentStyle? slot, ref bool valid)
    {
        ContentFile? curTop = ComponentStylesTopOverride(GUIStyle.ComponentStyles);
        if (!ReferenceEquals(curTop, cachedNamedStyleOverrideFile))
        {
            cachedNamedStyleOverrideFile = curTop;
            cachedContainedDefaultStyleValid = false;
            cachedInnerGlowSmallStyleValid = false;
            cachedLockIconStyleValid = false;
        }
        if (!valid)
        {
            slot = GUIStyle.GetComponentStyle(id);
            valid = true;
        }
        return slot;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static string GetStackCountString(int count)
    {
        return (uint)count < (uint)StackCountStrings.Length ? StackCountStrings[count] : "x" + count;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void EnsureDrawSlotHooksCurrent()
    {
        Func<bool>? isInv = pluginDataIsCacheInvalidated;
        Func<object?>? getDels = pluginDataGetCachedDelegatesObj;
        if (isInv == null || getDels == null) { return; }
        if (!isInv() && ReferenceEquals(lastPluginCachedDelegatesRef, getDels()))
        {
            return;
        }
        RefreshDrawSlotHooks();
    }

    private static void RefreshDrawSlotHooks()
    {
        if (pluginDataGetBgHooks != null)
        {
            ImmutableHashSet<PluginDrawSlotBackgroundDelegate> set = pluginDataGetBgHooks();
            if (set.Count == 0)
            {
                cachedDrawSlotBgHooks = Array.Empty<PluginDrawSlotBackgroundDelegate>();
            }
            else
            {
                var arr = new PluginDrawSlotBackgroundDelegate[set.Count];
                int idx = 0;
                foreach (PluginDrawSlotBackgroundDelegate h in set)
                {
                    arr[idx++] = h;
                }
                cachedDrawSlotBgHooks = arr;
            }
        }
        if (pluginDataGetFgHooks != null)
        {
            ImmutableHashSet<PluginDrawSlotForegroundDelegate> set = pluginDataGetFgHooks();
            if (set.Count == 0)
            {
                cachedDrawSlotFgHooks = Array.Empty<PluginDrawSlotForegroundDelegate>();
            }
            else
            {
                var arr = new PluginDrawSlotForegroundDelegate[set.Count];
                int idx = 0;
                foreach (PluginDrawSlotForegroundDelegate h in set)
                {
                    arr[idx++] = h;
                }
                cachedDrawSlotFgHooks = arr;
            }
        }
        if (pluginDataGetCachedDelegatesObj != null)
        {
            lastPluginCachedDelegatesRef = pluginDataGetCachedDelegatesObj();
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool HasNonAnyAllowedSlot(HashSet<InvSlotType> allowed)
    {
        foreach (InvSlotType s in allowed)
        {
            if (s != InvSlotType.Any) { return true; }
        }
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool AnyAllowedSlotHasFlag(Item item, InvSlotType flag)
    {
        foreach (InvSlotType s in ItemAllowedSlots(item))
        {
            if ((s & flag) == flag) { return true; }
        }
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool AnyAllowedSlotMatchesHealthInterface(Item item)
    {
        foreach (InvSlotType s in ItemAllowedSlots(item))
        {
            if ((CharacterInventory.HealthInterfaceSlots & s) != 0) { return true; }
        }
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool AnyItemInBothLists(List<Item> a, List<Item> b)
    {
        for (int i = 0; i < a.Count; i++)
        {
            if (b.Contains(a[i])) { return true; }
        }
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool AllItemsInList(List<Item> items, List<Item> target)
    {
        for (int i = 0; i < items.Count; i++)
        {
            if (!target.Contains(items[i])) { return false; }
        }
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool ContainsVisualSlot(HashSet<Inventory.SlotReference> set, VisualSlot slot)
    {
        if (set.Count == 0) { return false; }
        foreach (Inventory.SlotReference s in set)
        {
            if (ReferenceEquals(s.Slot, slot)) { return true; }
        }
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool ItemHasComponentOfType(Item item, Type componentType)
    {
        List<ItemComponent> comps = item.Components;
        for (int i = 0; i < comps.Count; i++)
        {
            if (componentType.IsInstanceOfType(comps[i])) { return true; }
        }
        return false;
    }

    private static bool IsHoldingSprayer(Character character)
    {
        Type? st = sprayerType;
        CharacterInventory? inv = character.Inventory;
        if (st == null || inv == null) { return false; }
        Item? right = inv.GetItemInLimbSlot(InvSlotType.RightHand);
        if (right != null && ItemHasComponentOfType(right, st)) { return true; }
        Item? left = inv.GetItemInLimbSlot(InvSlotType.LeftHand);
        if (left != null && !ReferenceEquals(left, right) && ItemHasComponentOfType(left, st)) { return true; }
        return false;
    }

    private static bool CanGoInHealthInterfaceSlotFast(Item item)
    {
        if (AnyAllowedSlotMatchesHealthInterface(item))
        {
            return true;
        }
        if (item.GetRootInventoryOwner() is Character character && character.Inventory is { } characterInventory)
        {
            InvSlotType[] flags = HealthInterfaceIndividualFlags;
            for (int i = 0; i < flags.Length; i++)
            {
                if (characterInventory.GetItemInLimbSlot(flags[i])?.GetComponent<ItemContainer>() is ItemContainer itemContainer &&
                    itemContainer.AllowDragAndDrop &&
                    itemContainer.CanBeContained(item) &&
                    (itemContainer.Inventory.CanBePut(item) || itemContainer.AllowSwappingContainedItems))
                {
                    return true;
                }
            }
        }
        return false;
    }

    private static bool Pre_CharacterInventory_DrawOwn(CharacterInventory __instance, SpriteBatch spriteBatch, bool __runOriginal)
    {
        if (!__runOriginal || !canFastCharInvDrawOwn || __instance == null || spriteBatch == null)
        {
            return true;
        }

        Character character = CharInvCharacter(__instance);
        if (!__instance.AccessibleWhenAlive && !character.IsDead && !__instance.AccessibleByOwner) { return false; }

        int capacity = __instance.Capacity;
        if (capacity == 0) { return false; }

        if (__instance.visualSlots == null) { __instance.CreateSlots(); }

        Point screenRes = CharInvScreenResolution(__instance);
        ref float prevUIScale = ref InvPrevUIScale(__instance);
        ref float prevHUDScale = ref InvPrevHUDScale(__instance);
        float curUIScale = Inventory.UIScale;
        float curHUDScale = GUI.Scale;
        CharacterInventory.Layout layout = CharInvLayout(__instance);

        if (GameMain.GraphicsWidth != screenRes.X ||
            GameMain.GraphicsHeight != screenRes.Y ||
            prevUIScale != curUIScale ||
            prevHUDScale != curHUDScale)
        {
            __instance.CreateSlots();
            CharInvSetSlotPositions(__instance, layout);
            prevUIScale = curUIScale;
            prevHUDScale = curHUDScale;
        }

        if (layout == CharacterInventory.Layout.Center)
        {
            CharInvCalcBgFrame(__instance);
            Rectangle bgFrame = __instance.BackgroundFrame;
            GUI.DrawRectangle(spriteBatch, bgFrame, Color.Black * 0.8f, true);
            GUI.DrawString(
                spriteBatch,
                new Vector2((int)(bgFrame.Center.X - GUIStyle.Font.MeasureString(character.Name).X / 2), (int)bgFrame.Y + 5),
                character.Name,
                Color.White * 0.9f);
        }

        Inventory.ItemSlot[] slots = InvSlots(__instance);
        VisualSlot[] visualSlots = __instance.visualSlots!;
        InvSlotType[] slotTypes = __instance.SlotTypes;
        List<Item> draggingItems = Inventory.DraggingItems;
        bool hasDragging = draggingItems.Count > 0;

        for (int i = 0; i < capacity; i++)
        {
            if (__instance.HideSlot(i) || (CharacterInventory.HealthInterfaceSlots & slotTypes[i]) == slotTypes[i]) { continue; }

            List<Item> slotItems = ItemSlotItems(slots[i]);
            bool drawItem = !hasDragging || !AllItemsInList(slotItems, draggingItems) || visualSlots[i].MouseOn();
            Item? firstItem = slotItems.Count > 0 ? slotItems[0] : null;

            Inventory.DrawSlot(spriteBatch, __instance, visualSlots[i], firstItem, i, drawItem, slotTypes[i]);
        }

        VisualSlot? highlightedQuickUseSlot = null;
        Rectangle inventoryArea = Rectangle.Empty;
        Dictionary<InvSlotType, Sprite> limbSlotIcons = CharacterInventory.LimbSlotIcons;
        Vector2 mousePos = PlayerInput.MousePosition;
        bool locked = __instance.Locked;

        for (int i = 0; i < capacity; i++)
        {
            if (__instance.HideSlot(i)) { continue; }

            VisualSlot vSlot = visualSlots[i];
            inventoryArea = inventoryArea == Rectangle.Empty ? vSlot.InteractRect : Rectangle.Union(inventoryArea, vSlot.InteractRect);

            List<Item> slotItems = ItemSlotItems(slots[i]);
            if (slotItems.Count == 0)
            {
                if ((CharacterInventory.ProstheticSlots & slotTypes[i]) != slotTypes[i] &&
                    limbSlotIcons.TryGetValue(slotTypes[i], out Sprite? icon))
                {
                    icon.Draw(spriteBatch, vSlot.Rect.Center.ToVector2() + vSlot.DrawOffset, GUIStyle.EquipmentSlotIconColor, origin: icon.size / 2, scale: vSlot.Rect.Width / icon.size.X);
                }
                continue;
            }

            Item firstItem = slotItems[0];
            bool draggingFromSlot = hasDragging && AnyItemInBothLists(draggingItems, slotItems);
            HashSet<InvSlotType> allowedSlots = ItemAllowedSlots(firstItem);
            bool hasNonAnySlot = HasNonAnyAllowedSlot(allowedSlots);

            if ((draggingFromSlot && !vSlot.InteractRect.Contains(mousePos)) || !hasNonAnySlot)
            {
                if ((CharacterInventory.ProstheticSlots & slotTypes[i]) != slotTypes[i] &&
                    limbSlotIcons.TryGetValue(slotTypes[i], out Sprite? icon))
                {
                    icon.Draw(spriteBatch, vSlot.Rect.Center.ToVector2() + vSlot.DrawOffset, GUIStyle.EquipmentSlotIconColor, origin: icon.size / 2, scale: vSlot.Rect.Width / icon.size.X);
                }
                continue;
            }

            if (draggingFromSlot && !vSlot.IsHighlighted) { continue; }

            bool inHandSlot = false;
            if (__instance.IsInLimbSlot(firstItem, InvSlotType.LeftHand))
            {
                Sprite icon = limbSlotIcons[InvSlotType.LeftHand];
                icon.Draw(spriteBatch, new Vector2(vSlot.Rect.X, vSlot.Rect.Bottom) + vSlot.DrawOffset, Color.White * 0.6f, origin: new Vector2(icon.size.X * 0.35f, icon.size.Y * 0.75f), scale: vSlot.Rect.Width / icon.size.X * 0.7f);
                inHandSlot = true;
            }
            if (__instance.IsInLimbSlot(firstItem, InvSlotType.RightHand))
            {
                Sprite icon = limbSlotIcons[InvSlotType.RightHand];
                icon.Draw(spriteBatch, new Vector2(vSlot.Rect.Right, vSlot.Rect.Bottom) + vSlot.DrawOffset, Color.White * 0.6f, origin: new Vector2(icon.size.X * 0.65f, icon.size.Y * 0.75f), scale: vSlot.Rect.Width / icon.size.X * 0.7f);
                inHandSlot = true;
            }

            bool showEquipButton = hasNonAnySlot && allowedSlots.Count > 1;
            if (!showEquipButton) { continue; }
            if (inHandSlot && !firstItem.CanBeUnheld) { continue; }

            GUIComponent.ComponentState state = vSlot.EquipButtonState;
            if (state == GUIComponent.ComponentState.Hover)
            {
                highlightedQuickUseSlot = vSlot;
            }

            Color color = locked ? Color.White * 0.5f : Color.White;
            Rectangle equipBtnRect = vSlot.EquipButtonRect;
            Vector2 indicatorScale = new Vector2(
                equipBtnRect.Size.X / Inventory.EquippedIndicator.size.X,
                equipBtnRect.Size.Y / Inventory.EquippedIndicator.size.Y);

            bool isEquipped = character.HasEquippedItem(firstItem);
            Sprite sprite = state switch
            {
                GUIComponent.ComponentState.None
                    => isEquipped ? Inventory.EquippedIndicator : Inventory.UnequippedIndicator,
                GUIComponent.ComponentState.Hover
                    => isEquipped ? Inventory.EquippedHoverIndicator : Inventory.UnequippedHoverIndicator,
                GUIComponent.ComponentState.Pressed
                or GUIComponent.ComponentState.Selected
                or GUIComponent.ComponentState.HoverSelected
                    => isEquipped ? Inventory.EquippedClickedIndicator : Inventory.UnequippedClickedIndicator,
                _ => throw new NotImplementedException()
            };
            sprite.Draw(spriteBatch, equipBtnRect.Center.ToVector2(), color, Inventory.EquippedIndicator.Origin, 0, indicatorScale);
        }

        if (locked)
        {
            GUI.DrawRectangle(spriteBatch, inventoryArea, new Color(30, 30, 30, 100), isFilled: true);
            Sprite? lockIcon = GetCachedNamedStyle(LockIconId, ref cachedLockIconStyle, ref cachedLockIconStyleValid)?.GetDefaultSprite();
            lockIcon?.Draw(spriteBatch, inventoryArea.Center.ToVector2(), scale: Math.Min(inventoryArea.Height / lockIcon.size.Y * 0.7f, 1.0f));
            if (inventoryArea.Contains(mousePos))
            {
                if (character.LockHands)
                {
                    GUIComponent.DrawToolTip(spriteBatch, TextManager.Get("handcuffed"), new Rectangle(inventoryArea.Center - new Point(inventoryArea.Height / 2), new Point(inventoryArea.Height)));
                }
                else if (character.BothHandsDisabled)
                {
                    GUIComponent.DrawToolTip(spriteBatch, TextManager.Get("inventorylocked.handslost"), new Rectangle(inventoryArea.Center - new Point(inventoryArea.Height / 2), new Point(inventoryArea.Height)));
                }
            }
        }
        else if (highlightedQuickUseSlot != null && highlightedQuickUseSlot.QuickUseButtonToolTip is { } quickTip && !string.IsNullOrEmpty(quickTip.Value))
        {
            GUIComponent.DrawToolTip(spriteBatch, quickTip, highlightedQuickUseSlot.EquipButtonRect);
        }

        FastCharInvDraws++;
        return false;
    }

    private static bool Pre_Inventory_DrawSlot(
        SpriteBatch spriteBatch,
        Inventory? inventory,
        VisualSlot slot,
        Item? item,
        int slotIndex,
        bool drawItem,
        InvSlotType type,
        bool __runOriginal)
    {
        if (!__runOriginal || !canFastInvDrawSlot || spriteBatch == null || slot == null)
        {
            return true;
        }

        Rectangle rect = slot.Rect;
        rect.Location += slot.DrawOffset.ToPoint();

        if (slot.HighlightColor.A > 0)
        {
            float inflateAmount = (slot.HighlightColor.A / 255.0f) * slot.HighlightScaleUpAmount * 0.5f;
            rect.Inflate(rect.Width * inflateAmount, rect.Height * inflateAmount);
        }

        Color slotColor = Color.White;
        Item? parentItem = inventory?.Owner as Item;
        if (parentItem != null && !parentItem.IsPlayerTeamInteractable) { slotColor = Color.Gray; }

        ItemContainer? itemContainer = item?.GetComponent<ItemContainer>();
        Inventory.SlotReference? selectedSlot = InvSelectedSlot(null);
        Inventory.ItemSlot[]? invSlots = inventory != null ? InvSlots(inventory) : null;
        List<Item> draggingItems = Inventory.DraggingItems;
        bool hasDragging = draggingItems.Count > 0;

        if (itemContainer != null && (itemContainer.InventoryTopSprite != null || itemContainer.InventoryBottomSprite != null))
        {
            if (!ContainsVisualSlot(InvHighlightedSubSlots(null), slot))
            {
                itemContainer.InventoryBottomSprite?.Draw(spriteBatch, new Vector2(rect.Center.X, rect.Y), 0, Inventory.UIScale);
                itemContainer.InventoryTopSprite?.Draw(spriteBatch, new Vector2(rect.Center.X, rect.Y), 0, Inventory.UIScale);
            }
            drawItem = false;
        }
        else
        {
            Sprite slotSprite = slot.SlotSprite ?? Inventory.SlotSpriteSmall;
            if (inventory != null && inventory.Locked) { slotColor = Color.Gray * 0.5f; }
            spriteBatch.Draw(slotSprite.Texture, rect, slotSprite.SourceRect, slotColor);

            if (SubEditorScreen.IsSubEditor() && PlayerInput.IsCtrlDown() && ReferenceEquals(selectedSlot?.Slot, slot))
            {
                GUI.DrawRectangle(spriteBatch, rect, GUIStyle.Red * 0.3f, isFilled: true);
            }

            bool canBePut = false;
            if (hasDragging && inventory != null && invSlots != null && inventory.visualSlots != null && slotIndex > -1 && slotIndex < inventory.visualSlots.Length)
            {
                Item firstDragging = draggingItems[0];
                Inventory.ItemSlot? targetSlot = invSlots[slotIndex];
                List<Item>? targetItems = targetSlot != null ? ItemSlotItems(targetSlot) : null;
                Item? itemInSlot = targetItems != null && targetItems.Count > 0 ? targetItems[0] : null;
                if (inventory.CanBePutInSlot(firstDragging, slotIndex))
                {
                    canBePut = true;
                }
                else if (itemInSlot?.OwnInventory != null &&
                         itemInSlot.OwnInventory.CanBePut(firstDragging) &&
                         itemInSlot.OwnInventory.Container.AllowDragAndDrop &&
                         itemInSlot.OwnInventory.Container.DrawInventory)
                {
                    canBePut = true;
                }
                else if (targetSlot == null &&
                         Character.Controlled != null &&
                         ReferenceEquals(inventory, Character.Controlled.Inventory) &&
                         !AnyAllowedSlotHasFlag(firstDragging, Character.Controlled.Inventory.SlotTypes[slotIndex]) &&
                         Character.Controlled.Inventory.CanBeAutoMovedToCorrectSlots(firstDragging))
                {
                    canBePut = true;
                }
            }

            if (canBePut && ReferenceEquals(selectedSlot?.Slot, slot) && slot.MouseOn())
            {
                GUIStyle.UIGlow.Draw(spriteBatch, rect, GUIStyle.Green);
            }

            if (item != null && drawItem)
            {
                if (!item.IsFullCondition && !item.Prefab.HideConditionBar && (itemContainer == null || !itemContainer.ShowConditionInContainedStateIndicator))
                {
                    int dir = slot.SubInventoryDir;
                    Rectangle conditionIndicatorArea;
                    if (itemContainer != null && itemContainer.ShowContainedStateIndicator)
                    {
                        int h = (int)(10 * GUI.Scale);
                        conditionIndicatorArea = new Rectangle(rect.X, rect.Bottom - h, rect.Width, h);
                    }
                    else
                    {
                        int indH = Inventory.ContainedIndicatorHeight;
                        conditionIndicatorArea = new Rectangle(
                            rect.X,
                            dir < 0 ? rect.Bottom + HUDLayoutSettings.Padding / 2 : rect.Y - HUDLayoutSettings.Padding / 2 - indH,
                            rect.Width,
                            indH);
                        conditionIndicatorArea.Inflate(-4, 0);
                    }

                    GUIComponentStyle? indicatorStyle = GetCachedNamedStyle(ContainedStateDefaultId, ref cachedContainedDefaultStyle, ref cachedContainedDefaultStyleValid);
                    Sprite? indicatorSprite = indicatorStyle?.GetDefaultSprite();
                    Sprite? emptyIndicatorSprite = indicatorStyle?.GetSprite(GUIComponent.ComponentState.Hover);
                    InvDrawItemStateIndicator(null, spriteBatch, inventory, indicatorSprite, emptyIndicatorSprite, conditionIndicatorArea, item.Condition / item.MaxCondition, false);
                }

                if (itemContainer != null && itemContainer.ShowContainedStateIndicator && itemContainer.Capacity > 0)
                {
                    float containedState = GetContainedIndicatorStateNoAlloc(itemContainer);
                    int dir = slot.SubInventoryDir;
                    int indH = Inventory.ContainedIndicatorHeight;
                    Rectangle containedIndicatorArea = new Rectangle(
                        rect.X,
                        dir < 0 ? rect.Bottom + HUDLayoutSettings.Padding / 2 : rect.Y - HUDLayoutSettings.Padding / 2 - indH,
                        rect.Width,
                        indH);
                    containedIndicatorArea.Inflate(-4, 0);

                    Sprite? indicatorSprite = itemContainer.ContainedStateIndicator ?? itemContainer.IndicatorStyle?.GetDefaultSprite();
                    Sprite? emptyIndicatorSprite = itemContainer.ContainedStateIndicatorEmpty ?? itemContainer.IndicatorStyle?.GetSprite(GUIComponent.ComponentState.Hover);
                    bool usingDefaultSprite = itemContainer.IndicatorStyle != null && itemContainer.IndicatorStyle.Name == ContainedStateDefaultId;

                    bool pulsate = !usingDefaultSprite &&
                                   containedState >= 0.0f &&
                                   containedState < 0.25f &&
                                   Character.Controlled != null &&
                                   ReferenceEquals(inventory, Character.Controlled.Inventory) &&
                                   Character.Controlled.HasEquippedItem(item);

                    InvDrawItemStateIndicator(null, spriteBatch, inventory, indicatorSprite, emptyIndicatorSprite, containedIndicatorArea, containedState, pulsate);
                }

                if (item.Quality != 0)
                {
                    GUIComponentStyle? style = GetCachedNamedStyle(InnerGlowSmallId, ref cachedInnerGlowSmallStyle, ref cachedInnerGlowSmallStyleValid);
                    if (style == null)
                    {
                        GUI.DrawRectangle(spriteBatch, rect, GUIStyle.GetQualityColor(item.Quality) * 0.7f);
                    }
                    else if (style.Sprites.TryGetValue(GUIComponent.ComponentState.None, out List<UISprite>? noneSprites) && noneSprites.Count > 0)
                    {
                        noneSprites[0]?.Draw(spriteBatch, rect, GUIStyle.GetQualityColor(item.Quality) * 0.5f);
                    }
                }

                EnsureDrawSlotHooksCurrent();
                PluginDrawSlotBackgroundDelegate[] bgHooks = cachedDrawSlotBgHooks;
                for (int h = 0; h < bgHooks.Length; h++)
                {
                    bgHooks[h](spriteBatch, inventory!, slot, item, slotIndex, drawItem, type);
                }
            }
            else
            {
                Sprite? slotIcon = (inventory as ItemInventory)?.Container?.GetSlotIcon(slotIndex);
                slotIcon?.Draw(spriteBatch, rect.Center.ToVector2(), GUIStyle.EquipmentSlotIconColor, scale: Math.Min(rect.Width / slotIcon.size.X, rect.Height / slotIcon.size.Y) * 0.8f);
            }
        }

        if (GameMain.DebugDraw)
        {
            GUI.DrawRectangle(spriteBatch, rect, Color.White, false, 0, 1);
            GUI.DrawRectangle(spriteBatch, slot.EquipButtonRect, Color.White, false, 0, 1);
        }

        if (slot.HighlightColor != Color.Transparent)
        {
            GUIStyle.UIGlow.Draw(spriteBatch, rect, slot.HighlightColor);
        }

        if (item != null && drawItem)
        {
            Sprite sprite = item.OverrideInventorySprite ?? item.Prefab.InventoryIcon ?? item.Sprite;
            float scale = Math.Min(Math.Min((rect.Width - 10) / sprite.size.X, (rect.Height - 10) / sprite.size.Y), 2.0f);
            Vector2 itemPos = rect.Center.ToVector2();
            if (itemPos.Y > GameMain.GraphicsHeight)
            {
                itemPos.Y -= Math.Min(
                    (itemPos.Y + sprite.size.Y / 2 * scale) - GameMain.GraphicsHeight,
                    (itemPos.Y - sprite.size.Y / 2 * scale) - rect.Y);
            }

            float rotation = 0.0f;
            if (slot.HighlightColor.A > 0)
            {
                rotation = (float)Math.Sin(slot.HighlightTimer * MathHelper.TwoPi) * slot.HighlightTimer * 0.3f;
            }

            Color spriteColor = ReferenceEquals(sprite, item.Sprite) ? GetItemSpriteColorNoAlloc(item) : GetItemInventoryIconColorNoAlloc(item);
            List<Item>? slotItems = invSlots != null ? ItemSlotItems(invSlots[slotIndex]) : null;

            if (inventory != null && slotItems != null)
            {
                bool dim = inventory.Locked;
                if (!dim)
                {
                    Character? controlled = Character.Controlled;
                    bool allUninteractable = true;
                    for (int k = 0; k < slotItems.Count; k++)
                    {
                        if (slotItems[k].IsInteractable(controlled))
                        {
                            allUninteractable = false;
                            break;
                        }
                    }
                    dim = allUninteractable;
                }
                if (!dim)
                {
                    bool allStuck = true;
                    for (int k = 0; k < slotItems.Count; k++)
                    {
                        if (!slotItems[k].IsStuckInHandSlot)
                        {
                            allStuck = false;
                            break;
                        }
                    }
                    dim = allStuck;
                }
                if (dim)
                {
                    spriteColor *= 0.5f;
                }
            }

            if (CharacterHealth.OpenHealthWindow != null &&
                (CharacterHealth.OpenHealthWindow.ProsthesisOverlayEnabled ?
                    !CanGoInHealthInterfaceSlotFast(item) :
                    !item.UseInHealthInterface))
            {
                spriteColor = Color.Lerp(spriteColor, Color.TransparentBlack, 0.5f);
            }
            else
            {
                sprite.Draw(spriteBatch, itemPos + Vector2.One * 2, Color.Black * 0.6f, rotate: rotation, scale: scale);
            }
            sprite.Draw(spriteBatch, itemPos, spriteColor, rotation, scale);

            if (item.OrderedToBeIgnored)
            {
                if (OrderPrefab.Prefabs.TryGet(Tags.IgnoreThis, out OrderPrefab? ignoreOrder) && ignoreOrder != null)
                {
                    DrawSlotSideIcon(spriteBatch, rect, ignoreOrder.SymbolSprite, Direction.Right, TextManager.Get("tooltip.ignored"), ignoreOrder.Color, out bool mouseOn);
                    if (mouseOn) { InvAvailableContextualOrder(null) = (item, Tags.UnignoreThis); }
                }
            }
            else if (Item.DeconstructItems.Count > 0 && Item.DeconstructItems.Contains(item) &&
                     OrderPrefab.Prefabs.TryGet(Tags.DeconstructThis, out OrderPrefab? deconstructOrder) && deconstructOrder != null)
            {
                DrawSlotSideIcon(spriteBatch, rect, deconstructOrder.SymbolSprite, Direction.Right, TextManager.Get("tooltip.markedfordeconstruction"), GUIStyle.Red, out bool mouseOn);
                if (mouseOn) { InvAvailableContextualOrder(null) = (item, Tags.DontDeconstructThis); }
            }
            else
            {
                bool anyIllegitimate = item.Illegitimate;
                if (!anyIllegitimate && slotItems != null)
                {
                    for (int k = 0; k < slotItems.Count; k++)
                    {
                        if (slotItems[k].Illegitimate)
                        {
                            anyIllegitimate = true;
                            break;
                        }
                    }
                }
                if (anyIllegitimate && CharacterInventory.LimbSlotIcons.TryGetValue(InvSlotType.LeftHand, out Sprite? stolenIcon))
                {
                    DrawSlotSideIcon(spriteBatch, rect, stolenIcon, Direction.Left, TextManager.Get("tooltip.stolenitem"), GUIStyle.Red, out _);
                }
            }

            EnsureDrawSlotHooksCurrent();
            PluginDrawSlotForegroundDelegate[] fgHooks = cachedDrawSlotFgHooks;
            for (int h = 0; h < fgHooks.Length; h++)
            {
                fgHooks[h](spriteBatch, inventory!, slot, item, slotIndex, drawItem, type);
            }

            int maxStackSize = item.Prefab.GetMaxStackSize(inventory);
            if (inventory is ItemInventory itemInventory)
            {
                maxStackSize = Math.Min(maxStackSize, itemInventory.Container.GetMaxStackSize(slotIndex));
            }
            if (maxStackSize > 1 && slotItems != null)
            {
                int itemCount;
                if (!hasDragging || slot.MouseOn())
                {
                    itemCount = slotItems.Count;
                }
                else
                {
                    itemCount = 0;
                    for (int k = 0; k < slotItems.Count; k++)
                    {
                        if (!draggingItems.Contains(slotItems[k])) { itemCount++; }
                    }
                }

                if (item.IsFullCondition || MathUtils.NearlyEqual(item.Condition, 0.0f) || itemCount > 1)
                {
                    Vector2 stackCountPos = new Vector2(rect.Right, rect.Bottom);
                    string stackCountText = GetStackCountString(itemCount);
                    stackCountPos -= GUIStyle.SmallFont.MeasureString(stackCountText) + new Vector2(4, 2);
                    GUIStyle.SmallFont.DrawString(spriteBatch, stackCountText, stackCountPos + Vector2.One, Color.Black);
                    GUIStyle.SmallFont.DrawString(spriteBatch, stackCountText, stackCountPos, Color.White);
                }
            }

            if (healingIsOnCooldown != null && healingIsOnCooldown() && item.HasTag(Tags.MedicalItem))
            {
                RectangleF cdRect = rect;
                cdRect.Height *= healingNormalizedCooldown!();
                cdRect.Y += rect.Height;
                GUI.DrawFilledRectangle(spriteBatch, cdRect, Color.White * 0.5f);
            }
        }

        if (inventory != null && !inventory.Locked && ReferenceEquals(Character.Controlled?.Inventory, inventory))
        {
            int keyIdx = slot.InventoryKeyIndex;
            ImmutableArray<KeyOrMouse> bindings = GameSettings.CurrentConfig.InventoryKeyMap.Bindings;
            if (keyIdx != -1 && keyIdx < bindings.Length)
            {
                Sprite hotkeySprite = InvSlotHotkeySprite(null);
                spriteBatch.Draw(hotkeySprite.Texture, rect.ScaleSize(1.15f), hotkeySprite.SourceRect, slotColor);

                float uiScale = Inventory.UIScale;
                GUIStyle.HotkeyFont.DrawString(
                    spriteBatch,
                    bindings[keyIdx].Name,
                    rect.Location.ToVector2() + new Vector2((int)(4.25f * uiScale), (int)Math.Ceiling(0.5f * uiScale)),
                    Color.Black,
                    rotation: 0.0f,
                    origin: Vector2.Zero,
                    scale: Vector2.One * GUI.AspectRatioAdjustment,
                    SpriteEffects.None,
                    layerDepth: 0.0f);
            }
        }

        FastInvSlotDraws++;
        return false;
    }

    private static void DrawSlotSideIcon(SpriteBatch spriteBatch, Rectangle rect, Sprite icon, Direction side, LocalizedString tooltip, Color color, out bool mouseOn)
    {
        Vector2 iconSize = new Vector2(25 * GUI.Scale);
        const float margin = 0.2f;
        Vector2 pos = new Vector2(
            side == Direction.Left ? rect.X + iconSize.X * margin : rect.Right - iconSize.X * margin,
            rect.Bottom - iconSize.Y * 1.2f);
        mouseOn = Vector2.Distance(PlayerInput.MousePosition, pos) < iconSize.X / 2;
        if (mouseOn)
        {
            InvSlotIconTooltip(null) = tooltip;
            color = Color.Lerp(color, Color.White, 0.5f);
        }
        icon.Draw(spriteBatch, pos, color: color, scale: iconSize.X / icon.size.X);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float GetHudDistanceBasedIconAlpha(Character character, ISpatialEntity target, float maxDistance = 1000.0f)
    {
        float dist = Vector2.Distance(character.WorldPosition, target.WorldPosition);
        return Math.Min((maxDistance - dist) / maxDistance * 2.0f, 1.0f);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool ShouldDrawOrderIcon(Order? o)
    {
        return o != null &&
               (o.TargetEntity is not Item i ||
                o.DrawIconWhenContained ||
                i.GetRootInventoryOwner() == i);
    }

    private static void DrawHudInteractionIcon(SpriteBatch spriteBatch, Camera cam, Character character, Entity? entity, Identifier iconStyle)
    {
        if (entity == null || entity.Removed) { return; }

        Hull? currentHull = entity switch
        {
            Character c => c.CurrentHull,
            Item it => it.CurrentHull,
            _ => null
        };
        Range<float> visibleRange = new Range<float>(currentHull == Character.Controlled?.CurrentHull ? 500.0f : 100.0f, float.PositiveInfinity);
        LocalizedString? label = null;
        if (entity is Character characterEntity)
        {
            if (characterEntity.IsDead || characterEntity.IsIncapacitated) { return; }
            if (characterEntity.CampaignInteractionType == CampaignMode.InteractionType.Examine)
            {
                if (Vector2.DistanceSquared(character.Position, entity.Position) > 500f * 500f) { return; }
                Body? body = Submarine.CheckVisibility(character.SimPosition, entity.SimPosition, ignoreLevel: true);
                if (body != null && !ReferenceEquals(body.UserData, entity)) { return; }
                visibleRange = new Range<float>(-100f, 500f);
            }
            label = characterEntity.Info?.Title;
        }

        if (GUIStyle.GetComponentStyle(iconStyle) is not GUIComponentStyle style) { return; }

        float dist = Vector2.Distance(character.WorldPosition, entity.WorldPosition);
        float distFactor = 1.0f - MathUtils.InverseLerp(1000.0f, 3000.0f, dist);
        float alpha = MathHelper.Lerp(0.3f, 1.0f, distFactor);
        GUI.DrawIndicator(
            spriteBatch,
            entity.DrawPosition,
            cam,
            visibleRange,
            style.GetDefaultSprite(),
            style.Color * alpha,
            label: label);
    }

    private static bool Pre_CharacterHUD_Draw(SpriteBatch spriteBatch, Character character, Camera cam, bool __runOriginal)
    {
        if (!__runOriginal || !canFastCharHudDraw || spriteBatch == null || character == null || cam == null)
        {
            return true;
        }
        if (GUI.DisableHUD) { return false; }

        GameSession? session = GameMain.GameSession;
        if (session?.GameMode != null && tutorialModeType != null && tutorialModeType.IsInstanceOfType(session.GameMode))
        {
            return true;
        }

        character.CharacterHealth.Alignment = Alignment.Right;

        CrewManager? crewManager = session?.CrewManager;
        if (crewManager != null)
        {
            HudOrderIndicatorCount(null).Clear();
            List<CrewManager.ActiveOrder> activeOrders = crewManager.ActiveOrders;
            for (int i = 0; i < activeOrders.Count; i++)
            {
                CrewManager.ActiveOrder activeOrder = activeOrders[i];
                if (!ShouldDrawOrderIcon(activeOrder.Order)) { continue; }

                if (activeOrder.FadeOutTime.HasValue)
                {
                    HudDrawOrderIndicator(
                        null,
                        spriteBatch,
                        cam,
                        character,
                        activeOrder.Order,
                        MathHelper.Clamp(activeOrder.FadeOutTime.Value / 10.0f, 0.2f, 1.0f),
                        true,
                        1.0f,
                        false);
                }
                else
                {
                    float iconAlpha = GetHudDistanceBasedIconAlpha(character, activeOrder.Order.TargetSpatialEntity, 450.0f);
                    if (iconAlpha <= 0.0f) { continue; }
                    HudDrawOrderIndicator(
                        null,
                        spriteBatch,
                        cam,
                        character,
                        activeOrder.Order,
                        iconAlpha,
                        false,
                        0.5f,
                        true);
                }
            }

            if (character.GetCurrentOrderWithTopPriority() is Order currentOrder && ShouldDrawOrderIcon(currentOrder))
            {
                HudDrawOrderIndicator(null, spriteBatch, cam, character, currentOrder, 1.0f, true, 1.0f, false);
            }
        }

        if (session != null)
        {
            List<Mission> missions = GameSessionMissions(session);
            for (int i = 0; i < missions.Count; i++)
            {
                Mission mission = missions[i];
                if (!mission.DisplayTargetHudIcons) { continue; }
                foreach (Entity target in mission.HudIconTargets)
                {
                    if (target.Submarine != character.Submarine || target.Removed) { continue; }
                    float alpha = GetHudDistanceBasedIconAlpha(character, target, mission.Prefab.HudIconMaxDistance);
                    if (alpha <= 0.0f) { continue; }
                    GUI.DrawIndicator(spriteBatch, target.DrawPosition, cam, 100.0f, mission.Prefab.HudIcon, mission.Prefab.HudIconColor * alpha);
                }
            }
        }

        List<Character.ObjectiveEntity> objEntities = CharActiveObjectiveEntities(character);
        for (int i = 0; i < objEntities.Count; i++)
        {
            HudDrawObjectiveIndicator(null, spriteBatch, cam, character, objEntities[i], 1.0f);
        }

        List<Item> brokenItems = HudBrokenItems(null);
        Sprite? brokenIconSprite = GUIStyle.BrokenIcon.Value?.Sprite;
        if (brokenIconSprite != null)
        {
            for (int i = 0; i < brokenItems.Count; i++)
            {
                Item brokenItem = brokenItems[i];
                if (!brokenItem.IsInteractable(character)) { continue; }
                float alpha = GetHudDistanceBasedIconAlpha(character, brokenItem);
                if (alpha <= 0.0f) { continue; }
                GUI.DrawIndicator(
                    spriteBatch,
                    brokenItem.DrawPosition,
                    cam,
                    100.0f,
                    brokenIconSprite,
                    Color.Lerp(GUIStyle.Red, GUIStyle.Orange * 0.5f, brokenItem.Condition / brokenItem.MaxCondition) * alpha);
            }
        }

        if (Item.DeconstructItems.Count > 0 && OrderPrefab.Prefabs.TryGet(Tags.DeconstructThis, out OrderPrefab? deconstructOrder) && deconstructOrder != null)
        {
            foreach (Item deconstructItem in Item.DeconstructItems)
            {
                if (deconstructItem.ParentInventory != null || deconstructItem.OrderedToBeIgnored) { continue; }
                if (deconstructItem.Submarine != character.Submarine || !deconstructItem.IsInteractable(character)) { continue; }
                float alpha = GetHudDistanceBasedIconAlpha(character, deconstructItem, 450f) * 0.7f;
                if (alpha <= 0.0f) { continue; }
                GUI.DrawIndicator(spriteBatch, deconstructItem.DrawPosition, cam, 100.0f, deconstructOrder.SymbolSprite, GUIStyle.Red, scaleMultiplier: 0.5f, overrideAlpha: alpha);
            }
        }

        bool isCampaignInterfaceOpen = CharacterHUD.IsCampaignInterfaceOpen;
        if (!character.IsIncapacitated && character.Stun <= 0.0f && !isCampaignInterfaceOpen &&
            (!character.IsKeyDown(InputType.Aim) || !IsHoldingSprayer(character)))
        {
            if (!character.ShowInteractionLabels)
            {
                if (character.FocusedCharacter is { CanBeSelected: true })
                {
                    HudDrawCharacterHoverTexts(null, spriteBatch, cam, character);
                }

                ref Item? focusedItem = ref HudFocusedItem(null);
                ref float focusedItemOverlayTimer = ref HudFocusedItemOverlayTimer(null);
                if (character.FocusedItem != null)
                {
                    if (!ReferenceEquals(focusedItem, character.FocusedItem))
                    {
                        focusedItemOverlayTimer = Math.Min(1.0f, focusedItemOverlayTimer);
                        CharacterHUD.RecreateHudTexts = true;
                    }
                    focusedItem = character.FocusedItem;
                }

                const float ItemOverlayDelay = 1.0f;
                if (focusedItem != null && focusedItemOverlayTimer > ItemOverlayDelay)
                {
                    Vector2 circlePos = cam.WorldToScreen(focusedItem.DrawPosition);
                    float circleSize = Math.Max(focusedItem.Rect.Width, focusedItem.Rect.Height) * 1.5f;
                    circleSize = MathHelper.Clamp(circleSize, 45.0f, 100.0f) * Math.Min((focusedItemOverlayTimer - 1.0f) * 5.0f, 1.0f);
                    if (circleSize > 0.0f)
                    {
                        Vector2 scale = new Vector2(circleSize / GUIStyle.FocusIndicator.FrameSize.X);
                        GUIStyle.FocusIndicator.Draw(
                            spriteBatch,
                            (int)((focusedItemOverlayTimer - 1.0f) * GUIStyle.FocusIndicator.FrameCount * 3.0f),
                            circlePos,
                            Color.LightBlue * 0.3f,
                            origin: GUIStyle.FocusIndicator.FrameSize.ToVector2() / 2,
                            rotate: (float)Timing.TotalTime,
                            scale: scale);
                    }

                    if (!GUI.DisableItemHighlights && !Inventory.DraggingItemToWorld)
                    {
                        bool hudTextsContextual = PlayerInput.KeyDown(InputType.ContextualCommand);
                        ref bool lastContextual = ref HudLastTextsContextual(null);
                        if (CharacterHUD.RecreateHudTexts || lastContextual != hudTextsContextual)
                        {
                            CharacterHUD.RecreateHudTexts = true;
                            lastContextual = hudTextsContextual;
                        }
                        List<ColoredText> hudTexts = focusedItem.GetHUDTexts(character, CharacterHUD.RecreateHudTexts);
                        CharacterHUD.RecreateHudTexts = false;

                        if (hudTexts.Count > 0)
                        {
                            int dir = Math.Sign(focusedItem.WorldPosition.X - character.WorldPosition.X);
                            ColoredText firstText = hudTexts[0];
                            Vector2 textSize = GUIStyle.Font.MeasureString(firstText.Text);
                            Vector2 largeTextSize = GUIStyle.SubHeadingFont.MeasureString(firstText.Text);

                            Vector2 startPos = cam.WorldToScreen(focusedItem.DrawPosition);
                            startPos.Y -= (hudTexts.Count + 1) * textSize.Y;
                            if (focusedItem.Sprite != null)
                            {
                                startPos.X += (int)(circleSize * 0.4f * dir);
                                startPos.Y -= (int)(circleSize * 0.4f);
                            }

                            Vector2 textPos = startPos;
                            if (dir == -1) { textPos.X -= largeTextSize.X; }

                            float alpha = MathHelper.Clamp((focusedItemOverlayTimer - ItemOverlayDelay) * 2.0f, 0.0f, 1.0f);
                            GUI.DrawString(spriteBatch, textPos, firstText.Text, firstText.Color * alpha, Color.Black * alpha * 0.7f, 2, font: GUIStyle.SubHeadingFont, ForceUpperCase.No);
                            startPos.X += dir * 10.0f * GUI.Scale;
                            textPos.X += dir * 10.0f * GUI.Scale;
                            textPos.Y += largeTextSize.Y;
                            for (int t = 1; t < hudTexts.Count; t++)
                            {
                                ColoredText coloredText = hudTexts[t];
                                if (dir == -1)
                                {
                                    textPos.X = (int)(startPos.X - GUIStyle.SmallFont.MeasureString(coloredText.Text).X);
                                }
                                GUI.DrawString(spriteBatch, textPos, coloredText.Text, coloredText.Color * alpha, Color.Black * alpha * 0.7f, 2, GUIStyle.SmallFont);
                                textPos.Y += textSize.Y;
                            }
                        }
                    }
                }
            }

            if (character.ShowInteractionLabels && character.ViewTarget == null)
            {
                drawInteractionLabels?.Invoke(spriteBatch, cam, character);
            }

            if (character.HUDProgressBars.Count > 0)
            {
                foreach (HUDProgressBar progressBar in character.HUDProgressBars.Values)
                {
                    progressBar.Draw(spriteBatch, cam);
                }
            }

            List<Character> chars = Character.CharacterList;
            for (int i = 0; i < chars.Count; i++)
            {
                Character npc = chars[i];
                if (npc.CampaignInteractionType == CampaignMode.InteractionType.None) { continue; }
                DrawHudInteractionIcon(spriteBatch, cam, character, npc, GetCampaignInteractionIconId(npc.CampaignInteractionType));
            }

            DrawHighlightedItemIcons(spriteBatch, character, cam);
        }

        bool hideHud = CharacterHUD.HideHUD;
        CharacterInventory? inv = character.Inventory;
        if (!hideHud)
        {
            if (character.SelectedItem != null &&
                (character.CanInteractWith(character.SelectedItem) || ReferenceEquals(Screen.Selected, GameMain.SubEditorScreen)))
            {
                character.SelectedItem.DrawHUD(spriteBatch, cam, character);
            }
            if (inv != null)
            {
                Inventory.ItemSlot[] invSlots = InvSlots(inv);
                for (int s = 0; s < invSlots.Length; s++)
                {
                    List<Item> sItems = ItemSlotItems(invSlots[s]);
                    for (int k = 0; k < sItems.Count; k++)
                    {
                        Item item = sItems[k];
                        if (!character.HasEquippedItem(item)) { continue; }
                        bool dup = false;
                        for (int prev = 0; prev < s; prev++)
                        {
                            if (ItemSlotItems(invSlots[prev]).Contains(item))
                            {
                                dup = true;
                                break;
                            }
                        }
                        if (!dup)
                        {
                            item.DrawHUD(spriteBatch, cam, character);
                        }
                    }
                }
            }
        }

        if (isCampaignInterfaceOpen)
        {
            FastCharHudDraws++;
            return false;
        }

        if (inv != null && !hideHud)
        {
            Inventory.ItemSlot[] invSlots = InvSlots(inv);
            InvSlotType[] slotTypes = inv.SlotTypes;
            int cap = inv.Capacity;
            for (int i = 0; i < cap; i++)
            {
                if (slotTypes[i] == InvSlotType.Any) { continue; }
                List<Item> sItems = ItemSlotItems(invSlots[i]);
                if (sItems.Count == 0) { continue; }
                Item item = sItems[0];
                bool dup = false;
                for (int j = 0; j < i; j++)
                {
                    if (slotTypes[j] != InvSlotType.Any)
                    {
                        List<Item> prevItems = ItemSlotItems(invSlots[j]);
                        if (prevItems.Count > 0 && ReferenceEquals(prevItems[0], item))
                        {
                            dup = true;
                            break;
                        }
                    }
                }
                if (dup) { continue; }
                List<ItemComponent> comps = item.Components;
                for (int c = 0; c < comps.Count; c++)
                {
                    ItemComponent ic = comps[c];
                    if (ic.DrawHudWhenEquipped) { ic.DrawHUD(spriteBatch, character); }
                }
            }
        }

        bool mouseOnPortrait = false;
        if (character.Stun <= 0.1f && !character.IsDead)
        {
            bool wiringMode = ReferenceEquals(Screen.Selected, GameMain.SubEditorScreen) && GameMain.SubEditorScreen.WiringMode;
            if (CharacterHealth.OpenHealthWindow == null && character.SelectedCharacter == null && !wiringMode)
            {
                if (character.Info != null && !character.ShouldLockHud())
                {
                    Rectangle infoArea = HUDLayoutSettings.BottomRightInfoArea;
                    character.Info.DrawBackground(spriteBatch);
                    character.Info.DrawJobIcon(
                        spriteBatch,
                        new Rectangle(
                            (int)(infoArea.X + infoArea.Width * 0.05f),
                            (int)(infoArea.Y + infoArea.Height * 0.1f),
                            (int)(infoArea.Width / 2),
                            (int)(infoArea.Height * 0.7f)),
                        character.Info.IsDisguisedAsAnother);
                    Rectangle portraitArea = HUDLayoutSettings.PortraitArea;
                    character.Info.DrawIcon(
                        spriteBatch,
                        new Vector2(portraitArea.Center.X - 12 * GUI.Scale, portraitArea.Center.Y),
                        portraitArea.Size.ToVector2(),
                        flip: true);
                    character.Info.DrawForeground(spriteBatch);
                }
                mouseOnPortrait = CharacterHUD.MouseOnCharacterPortrait() && !character.ShouldLockHud();
                if (mouseOnPortrait)
                {
                    GUIStyle.UIGlow.Draw(spriteBatch, HUDLayoutSettings.BottomRightInfoArea, GUIStyle.Green * 0.5f);
                }
            }
            if (CharacterHUD.ShouldDrawInventory(character))
            {
                character.Inventory.Locked = ReferenceEquals(character, Character.Controlled) && HudLockInventory(null, character);
                character.Inventory.DrawOwn(spriteBatch);
                character.Inventory.CurrentLayout = CharacterHealth.OpenHealthWindow == null && character.SelectedCharacter == null
                    ? CharacterInventory.Layout.Default
                    : CharacterInventory.Layout.Right;
            }
        }

        if (!character.IsIncapacitated && character.Stun <= 0.0f)
        {
            if (character.Params.CanInteract && character.SelectedCharacter?.Inventory != null)
            {
                if (character.SelectedCharacter.IsInventoryAccessibleTo(character))
                {
                    character.SelectedCharacter.Inventory.Locked = false;
                    character.SelectedCharacter.Inventory.CurrentLayout = CharacterInventory.Layout.Left;
                    character.SelectedCharacter.Inventory.DrawOwn(spriteBatch);
                }
                if (ReferenceEquals(CharacterHealth.OpenHealthWindow, character.SelectedCharacter.CharacterHealth))
                {
                    character.SelectedCharacter.CharacterHealth.Alignment = Alignment.Left;
                }
            }
        }

        if (mouseOnPortrait)
        {
            GUIComponent.DrawToolTip(
                spriteBatch,
                character.Info?.Job == null ? character.DisplayName : character.DisplayName + " (" + character.Info.Job.Name + ")",
                HUDLayoutSettings.PortraitArea,
                Anchor.BottomLeft,
                Pivot.BottomRight);
        }

        FastCharHudDraws++;
        return false;
    }

    private static void DrawHighlightedItemIcons(SpriteBatch spriteBatch, Character character, Camera cam)
    {
        // Item.IconStyle setter calls Item.CheckIsHighlighted(), which guarantees every Item
        // with IconStyle != null is present in MapEntity.highlightedEntities (HashSet<MapEntity>).
        HashSet<MapEntity>? highlighted = MapEntityHighlightedEntities(null);
        if (highlighted == null || highlighted.Count == 0) { return; }

        Submarine? charSub = character.Submarine;
        Vector2 charPos = character.Position;
        Vector2 charSimPos = character.SimPosition;

        foreach (MapEntity entity in highlighted)
        {
            if (entity is not Item item || item.Removed) { continue; }
            GUIComponentStyle? iconStyle = item.IconStyle;
            if (iconStyle is null || item.Submarine != charSub) { continue; }
            if (Vector2.DistanceSquared(charPos, item.Position) > 500f * 500f) { continue; }
            Body? body = Submarine.CheckVisibility(charSimPos, item.SimPosition, ignoreLevel: true);
            if (body != null && body.UserData as Item != item) { continue; }
            GUI.DrawIndicator(
                spriteBatch,
                item.DrawPosition + new Vector2(0f, item.RectHeight * 0.65f),
                cam,
                new Range<float>(-100f, 500.0f),
                iconStyle.GetDefaultSprite(),
                iconStyle.Color,
                createOffset: false);
        }
    }

    private static IEnumerable<CodeInstruction> Transpile_CharacterHUD_Draw(IEnumerable<CodeInstruction> instructions)
    {
        var list = new List<CodeInstruction>(instructions);
        FieldInfo? fItemList = typeof(Item).GetField(nameof(Item.ItemList), AF);
        FieldInfo? fCampInteract = typeof(Character).GetField(nameof(Character.CampaignInteractionType), AF);
        MethodInfo? mGetIconId = typeof(ClientDrawCoreOpt).GetMethod(nameof(GetCampaignInteractionIconId), AF);
        MethodInfo? mDrawItemIcons = typeof(ClientDrawCoreOpt).GetMethod(nameof(DrawHighlightedItemIcons), AF);
        MethodInfo? mToIdentifier = typeof(IdentifierExtensions).GetMethod(nameof(IdentifierExtensions.ToIdentifier), AF, null, new[] { typeof(string) }, null);

        if (fItemList == null || fCampInteract == null || mGetIconId == null || mDrawItemIcons == null || mToIdentifier == null)
        {
            return list;
        }

        bool patchedIconStr = false;
        bool patchedItemLoop = false;

        for (int i = 0; i <= list.Count - 7; i++)
        {
            if (list[i].opcode == OpCodes.Ldstr && (list[i].operand as string) == "CampaignInteractionIcon." &&
                list[i + 2].opcode == OpCodes.Ldflda && Equals(list[i + 2].operand, fCampInteract) &&
                list[i + 6].Calls(mToIdentifier))
            {
                CodeInstruction loadNpc = list[i + 1].Clone();
                loadNpc.labels.AddRange(list[i].labels);
                loadNpc.blocks.AddRange(list[i].blocks);

                var loadField = new CodeInstruction(OpCodes.Ldfld, fCampInteract);
                var callHelper = new CodeInstruction(OpCodes.Call, mGetIconId);

                list.RemoveRange(i, 7);
                list.InsertRange(i, new[] { loadNpc, loadField, callHelper });
                patchedIconStr = true;
                break;
            }
        }

        for (int i = 0; i < list.Count; i++)
        {
            if (list[i].opcode == OpCodes.Ldsfld && Equals(list[i].operand, fItemList))
            {
                bool isIconStyleLoop = false;
                for (int k = i + 1; k < Math.Min(list.Count, i + 16); k++)
                {
                    if (list[k].operand is MethodInfo mi && mi.Name == "get_IconStyle" && mi.DeclaringType == typeof(Item))
                    {
                        isIconStyleLoop = true;
                        break;
                    }
                }
                if (!isIconStyleLoop) { continue; }

                int endIdx = -1;
                for (int k = i + 1; k < Math.Min(list.Count, i + 120); k++)
                {
                    if (list[k].opcode == OpCodes.Endfinally)
                    {
                        endIdx = k;
                        break;
                    }
                }
                if (endIdx < 0) { continue; }

                var callSeq = new[]
                {
                    new CodeInstruction(OpCodes.Ldarg_0),
                    new CodeInstruction(OpCodes.Ldarg_1),
                    new CodeInstruction(OpCodes.Ldarg_2),
                    new CodeInstruction(OpCodes.Call, mDrawItemIcons)
                };
                callSeq[0].labels.AddRange(list[i].labels);

                list.RemoveRange(i, endIdx - i + 1);
                list.InsertRange(i, callSeq);
                patchedItemLoop = true;
                break;
            }
        }

        charHudTranspilerApplied = patchedIconStr || patchedItemLoop;
        return list;
    }

    private static bool HasPendingSalvageTarget(IEnumerable<Mission> missions)
    {
        Type? salvageType = salvageMissionType;
        Func<Mission, bool>? check = salvageAnyTargetNeedsRetrieve;
        if (salvageType == null || check == null) { return false; }

        if (missions is List<Mission> list)
        {
            for (int i = 0; i < list.Count; i++)
            {
                Mission m = list[i];
                if (salvageType.IsInstanceOfType(m) && check(m)) { return true; }
            }
            return false;
        }
        foreach (Mission m in missions)
        {
            if (salvageType.IsInstanceOfType(m) && check(m)) { return true; }
        }
        return false;
    }

    private static bool Pre_CampaignMode_DrawGameModeSpecific(
        CampaignMode __instance,
        SpriteBatch spriteBatch,
        bool __runOriginal)
    {
        if (!__runOriginal || !canFastCampaignDraw) { return true; }

        Color overlayColor = CampaignOverlayColor(__instance);
        if (overlayColor.A > 0)
        {
            Sprite? overlaySprite = CampaignOverlaySprite(__instance);
            if (overlaySprite != null)
            {
                GUI.DrawRectangle(spriteBatch, new Rectangle(0, 0, GameMain.GraphicsWidth, GameMain.GraphicsHeight), Color.Black * (overlayColor.A / 255.0f), isFilled: true);
                float scale = Math.Max(GameMain.GraphicsWidth / overlaySprite.size.X, GameMain.GraphicsHeight / overlaySprite.size.Y);
                overlaySprite.Draw(spriteBatch, new Vector2(GameMain.GraphicsWidth, GameMain.GraphicsHeight) / 2, overlayColor, overlaySprite.size / 2, scale: scale);
            }
            else
            {
                GUI.DrawRectangle(spriteBatch, new Rectangle(0, 0, GameMain.GraphicsWidth, GameMain.GraphicsHeight), overlayColor, isFilled: true);
            }
        }

        __instance.SlideshowPlayer?.DrawManually(spriteBatch);

        GUIButton endRoundButton = CampaignEndRoundButton(__instance);
        GUIButton? readyCheckButton = __instance.ReadyCheckButton;

        if (GUI.DisableHUD || GUI.DisableUpperHUD || __instance.ForceMapUI ||
            CoroutineManager.IsCoroutineRunning("LevelTransition") ||
            GameMain.GameSession?.DisallowLeavingLocation == true)
        {
            endRoundButton.Visible = false;
            if (readyCheckButton != null) { readyCheckButton.Visible = false; }
            return false;
        }
        if (Submarine.MainSub == null || Level.Loaded == null) { return false; }

        bool allowEndingRound = false;
        GUIComponentStyle? btnStyle = endRoundButton.Style;
        if (btnStyle != null)
        {
            endRoundButton.Color = btnStyle.Color;
            endRoundButton.HoverColor = btnStyle.HoverColor;
        }

        CampaignDrawCache? cache = campaignDrawCaches?.GetOrCreateValue(__instance);
        int langVer = TextManager.LanguageVersion;

        bool hasSalvageWarning = false;
        CampaignMode.TransitionType availableTransition = __instance.GetAvailableTransition(out _, out Submarine leavingSub);
        string? textTag = null;
        string? locName = null;
        bool isOutpostLeave = false;

        switch (availableTransition)
        {
            case CampaignMode.TransitionType.ProgressToNextLocation:
            case CampaignMode.TransitionType.ProgressToNextEmptyLocation:
                if (Level.Loaded.EndOutpost == null || !Level.Loaded.EndOutpost.DockedTo.Contains(leavingSub))
                {
                    textTag = availableTransition == CampaignMode.TransitionType.ProgressToNextLocation ? "EnterLocation" : "EnterEmptyLocation";
                    locName = Level.Loaded.EndLocation?.DisplayName.Value ?? "[ERROR]";
                    allowEndingRound = !__instance.ForceMapUI && !__instance.ShowCampaignUI;
                }
                break;
            case CampaignMode.TransitionType.LeaveLocation:
                textTag = "LeaveLocation";
                locName = Level.Loaded.StartLocation?.DisplayName.Value ?? "[ERROR]";
                allowEndingRound = !__instance.ForceMapUI && !__instance.ShowCampaignUI;
                break;
            case CampaignMode.TransitionType.ReturnToPreviousLocation:
            case CampaignMode.TransitionType.ReturnToPreviousEmptyLocation:
                if (Level.Loaded.StartOutpost == null || !Level.Loaded.StartOutpost.DockedTo.Contains(leavingSub))
                {
                    textTag = availableTransition == CampaignMode.TransitionType.ReturnToPreviousLocation ? "EnterLocation" : "EnterEmptyLocation";
                    locName = Level.Loaded.StartLocation?.DisplayName.Value ?? "[ERROR]";
                    allowEndingRound = !__instance.ForceMapUI && !__instance.ShowCampaignUI;
                }
                break;
            case CampaignMode.TransitionType.None:
            default:
                Character? ctrl = Character.Controlled;
                bool inFriendlySub = ctrl?.Submarine != null && ctrl.IsOnFriendlyTeam(ctrl.Submarine.TeamID);
                if (Level.Loaded.Type == LevelData.LevelType.Outpost && !Level.Loaded.IsEndBiome &&
                    (inFriendlySub || (ctrl?.CurrentHull?.OutpostModuleTags.Contains(AirlockIdentifier) ?? false)))
                {
                    if (HasPendingSalvageTarget(__instance.Missions))
                    {
                        hasSalvageWarning = true;
                        endRoundButton.Color = GUIStyle.Red * 0.7f;
                        endRoundButton.HoverColor = GUIStyle.Red;
                    }
                    textTag = "LeaveLocation";
                    locName = Level.Loaded.StartLocation?.DisplayName.Value ?? "[ERROR]";
                    isOutpostLeave = true;
                    allowEndingRound = !__instance.ForceMapUI && !__instance.ShowCampaignUI;
                }
                else
                {
                    allowEndingRound = false;
                }
                break;
        }

        if (Level.IsLoadedOutpost &&
            objectiveManagerAllCompleted != null &&
            !objectiveManagerAllCompleted() && __instance is not MultiPlayerCampaign)
        {
            if (Submarine.MainSub != null && Submarine.MainSub.GetConnectedSubs().Contains(Level.Loaded.StartOutpost))
            {
                allowEndingRound = false;
            }
        }

        if (readyCheckButton != null)
        {
            readyCheckButton.Visible = allowEndingRound && GameMain.GameSession != null && GameMain.GameSession.RoundDuration > 10.0f;
        }

        endRoundButton.Visible = allowEndingRound && Character.Controlled is { IsIncapacitated: false };
        if (endRoundButton.Visible)
        {
            bool canManageMap = CampaignMode.AllowedToManageCampaign(Barotrauma.Networking.ClientPermissions.ManageMap);
            if (canManageMap)
            {
                ref CampaignMode.TransitionType prevAuto = ref CampaignPrevAutoOpen(__instance);
                if (prevAuto != availableTransition && availableTransition == CampaignMode.TransitionType.ProgressToNextEmptyLocation)
                {
                    HintManager.OnAvailableTransition(availableTransition);
                    HintManager.Update();
                    __instance.Map.SelectLocation(-1);
                    endRoundButton.OnClicked(__instance.EndRoundButton, null);
                    prevAuto = availableTransition;
                }
            }

            ScalableFont? btnFont = endRoundButton.Font?.Value;
            uint btnFontSize = btnFont?.Size ?? 0;
            int btnWidth = endRoundButton.Rect.Width;

            LocalizedString buttonText;
            LocalizedString limitedLocalized;
            string limitedStr;

            if (cache != null &&
                cache.LanguageVersion == langVer &&
                cache.Transition == availableTransition &&
                cache.CanManageMap == canManageMap &&
                cache.IsOutpostLeave == isOutpostLeave &&
                cache.ButtonWidth == btnWidth &&
                ReferenceEquals(cache.FontRef, btnFont) &&
                cache.FontSize == btnFontSize &&
                (ReferenceEquals(cache.LocationName, locName) || string.Equals(cache.LocationName, locName, StringComparison.Ordinal)))
            {
                buttonText = cache.ButtonText;
                limitedLocalized = cache.LimitedLocalized;
                limitedStr = cache.LimitedText;
            }
            else
            {
                if (!canManageMap)
                {
                    buttonText = TextManager.Get("map");
                }
                else if (textTag != null)
                {
                    buttonText = TextManager.GetWithVariable(textTag, "[locationname]", locName ?? "[ERROR]");
                }
                else
                {
                    buttonText = LocalizedString.EmptyString;
                }

                limitedLocalized = endRoundButton.Font != null
                    ? ToolBox.LimitString(buttonText.Value, endRoundButton.Font, btnWidth - 5)
                    : buttonText;
                limitedStr = limitedLocalized.Value;

                if (cache != null)
                {
                    cache.Transition = availableTransition;
                    cache.LocationName = locName;
                    cache.CanManageMap = canManageMap;
                    cache.IsOutpostLeave = isOutpostLeave;
                    cache.LanguageVersion = langVer;
                    cache.FontRef = btnFont;
                    cache.FontSize = btnFontSize;
                    cache.ButtonWidth = btnWidth;
                    cache.ButtonText = buttonText;
                    cache.LimitedText = limitedStr;
                    cache.LimitedLocalized = limitedLocalized;
                }
            }

            if (!string.Equals(endRoundButton.Text?.Value, limitedStr, StringComparison.Ordinal))
            {
                endRoundButton.Text = limitedLocalized;
            }

            if (hasSalvageWarning)
            {
                RichString salvageTip;
                if (cache != null && cache.SalvageTooltipLangVer == langVer)
                {
                    salvageTip = cache.SalvageTooltip;
                }
                else
                {
                    salvageTip = TextManager.Get("SalvageTargetNotInSub");
                    if (cache != null)
                    {
                        cache.SalvageTooltip = salvageTip;
                        cache.SalvageTooltipLangVer = langVer;
                    }
                }
                endRoundButton.ToolTip = salvageTip;
            }
            else if (endRoundButton.Text != buttonText)
            {
                endRoundButton.ToolTip = buttonText;
            }

            if (Character.Controlled?.CharacterHealth?.SuicideButton?.Visible ?? false)
            {
                endRoundButton.RectTransform.ScreenSpaceOffset = new Point(0, Character.Controlled.CharacterHealth.SuicideButton.Rect.Height);
            }
            else if (GameMain.Client != null && GameMain.Client.IsFollowSubTickBoxVisible)
            {
                endRoundButton.RectTransform.ScreenSpaceOffset = new Point(0, HUDLayoutSettings.Padding + GameMain.Client.FollowSubTickBox.Rect.Height);
            }
            else
            {
                endRoundButton.RectTransform.ScreenSpaceOffset = Point.Zero;
            }
        }

        endRoundButton.DrawManually(spriteBatch);
        if (__instance is MultiPlayerCampaign && readyCheckButton != null)
        {
            readyCheckButton.RectTransform.ScreenSpaceOffset = endRoundButton.RectTransform.ScreenSpaceOffset;
            readyCheckButton.DrawManually(spriteBatch);
            if (ReadyCheck.ReadyCheckCooldown > DateTime.Now)
            {
                float progress = (ReadyCheck.ReadyCheckCooldown - DateTime.Now).Seconds / 60.0f;
                readyCheckButton.Color = ToolBox.GradientLerp(progress, Color.White, GUIStyle.Red);
            }
        }

        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static GUIComponentStyle? GetActiveStyleFromSelector(PrefabSelector<GUIComponentStyle> sel, List<GUIComponentStyle> overrides)
    {
        // Exact mirror of PrefabSelector<T>.activePrefabInternal: overrides.Count > 0 ? overrides[0] : basePrefabInternal
        return overrides.Count > 0 ? overrides[0] : getStyleSelectorBase!(sel);
    }

    private static bool Pre_GUIComponent_get_Style(
        GUIComponent __instance,
        ref GUIComponentStyle? __result,
        bool __runOriginal)
    {
        if (!__runOriginal || !canFastGuiStyle) { return true; }

        Identifier[]? h = CompStyleHierarchy(__instance);
        if (h == null || h.Length == 0)
        {
            __result = null;
            return false;
        }

        ConditionalWeakTable<GUIComponent, GuiStyleCacheEntry>? table = guiStyleCaches;
        ConcurrentDictionary<Identifier, PrefabSelector<GUIComponentStyle>>? prefabsDict = componentStylesRawDict;
        if (table == null || prefabsDict == null || getStyleSelectorBase == null || getStyleSelectorOverrides == null) { return true; }

        ContentFile? topOverride = ComponentStylesTopOverride(GUIStyle.ComponentStyles);
        if (table.TryGetValue(__instance, out GuiStyleCacheEntry? entry) &&
            ReferenceEquals(entry.Hierarchy, h) &&
            entry.RootSelector != null &&
            entry.RootOverrides != null &&
            ReferenceEquals(entry.TopOverrideFile, topOverride) &&
            ReferenceEquals(GetActiveStyleFromSelector(entry.RootSelector, entry.RootOverrides), entry.RootStyle))
        {
            __result = entry.ResolvedStyle;
            return false;
        }

        if (!prefabsDict.TryGetValue(h[0], out PrefabSelector<GUIComponentStyle>? selector) || selector == null)
        {
            __result = null;
            return false;
        }

        List<GUIComponentStyle> overrides = getStyleSelectorOverrides(selector);
        GUIComponentStyle? root = GetActiveStyleFromSelector(selector, overrides);
        if (root == null)
        {
            __result = null;
            return false;
        }

        GUIComponentStyle? style = root;
        for (int i = 1; i < h.Length; i++)
        {
            if (style == null || !style.ChildStyles.TryGetValue(h[i], out style))
            {
                style = null;
                break;
            }
        }

        entry ??= table.GetOrCreateValue(__instance);
        entry.Hierarchy = h;
        entry.RootSelector = selector;
        entry.RootOverrides = overrides;
        entry.RootStyle = root;
        entry.TopOverrideFile = topOverride;
        entry.ResolvedStyle = style;

        __result = style;
        return false;
    }

    private static bool Pre_GUIComponentStyle_FromHierarchy(
        IReadOnlyList<Identifier>? hierarchy,
        ref GUIComponentStyle? __result,
        bool __runOriginal)
    {
        if (!__runOriginal || !canFastFromHierarchy) { return true; }
        if (hierarchy is null || hierarchy.Count == 0)
        {
            __result = null;
            return false;
        }

        GUIStyle.ComponentStyles.TryGet(hierarchy[0], out GUIComponentStyle? style);
        int count = hierarchy.Count;
        for (int i = 1; i < count; i++)
        {
            if (style is null)
            {
                __result = null;
                return false;
            }
            style.ChildStyles.TryGetValue(hierarchy[i], out style);
        }
        __result = style;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static List<UISprite>? ResolveSpritesForState(
        Dictionary<GUIComponent.ComponentState, List<UISprite>> sprites,
        GUIComponent.ComponentState targetState,
        SpriteFallBackState fallBackState,
        bool isSelected)
    {
        if (sprites.TryGetValue(targetState, out List<UISprite>? list) && list != null && list.Count > 0)
        {
            return list;
        }

        if (fallBackState == SpriteFallBackState.Toggle)
        {
            sprites.TryGetValue(isSelected ? GUIComponent.ComponentState.Selected : GUIComponent.ComponentState.None, out list);
            return list;
        }

        // SpriteFallBackState 0..4 matches GUIComponent.ComponentState 0..4 identically (None, Hover, Pressed, Selected, HoverSelected)
        if ((uint)fallBackState <= 4u)
        {
            sprites.TryGetValue((GUIComponent.ComponentState)(int)fallBackState, out list);
            return list;
        }

        return list;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static bool Pre_GUIComponent_Draw(
        GUIComponent __instance,
        SpriteBatch spriteBatch,
        bool __runOriginal)
    {
        if (!__runOriginal || !canFastGuiCompDraw) { return true; }
        if (!__instance.Visible) { return false; }

        FastGuiCompDraws++;
        Rectangle rect = __instance.Rect;
        GUIComponent.ComponentState state = __instance.State;

        ref Color currentColor = ref CompCurrentColor(__instance);
        CompGetBlendedColor(__instance, CompGetColor(__instance, state), ref currentColor);

        Dictionary<GUIComponent.ComponentState, List<UISprite>>? sprites = __instance.sprites;
        if (currentColor.A > 0)
        {
            if (sprites == null || sprites.Count == 0)
            {
                GUI.DrawRectangle(spriteBatch, rect, currentColor * (currentColor.A / 255.0f), true);
            }
            else
            {
                GUIComponent.ComponentState prevState = CompPreviousState(__instance);
                float crossFadeTime = __instance.SpriteCrossFadeTime;
                SpriteFallBackState fbState = __instance.FallBackState;
                bool selected = __instance.Selected;

                List<UISprite>? currentSprites = ResolveSpritesForState(sprites, state, fbState, selected);
                List<UISprite>? previousSprites = null;
                bool needPrevious = (prevState != state) || (crossFadeTime > 0.0f);
                if (needPrevious)
                {
                    previousSprites = ResolveSpritesForState(sprites, prevState, fbState, selected);
                }

                if (prevState != state && currentSprites != previousSprites && previousSprites != null && previousSprites.Count > 0)
                {
                    bool anyCurrentCrossFadeIn = false;
                    if (crossFadeTime > 0.0f && currentSprites != null)
                    {
                        for (int i = 0; i < currentSprites.Count; i++)
                        {
                            if (currentSprites[i].CrossFadeIn) { anyCurrentCrossFadeIn = true; break; }
                        }
                    }

                    Color previousColor = CompGetColor(__instance, prevState);
                    float spriteFadeTimer = CompSpriteFadeTimer(__instance);
                    Vector2 uvOffset = __instance.UVOffset;
                    SpriteEffects se = __instance.SpriteEffects;
                    for (int i = 0; i < previousSprites.Count; i++)
                    {
                        UISprite uiSprite = previousSprites[i];
                        float alphaMultiplier = crossFadeTime > 0.0f && (uiSprite.CrossFadeOut || anyCurrentCrossFadeIn)
                            ? MathUtils.InverseLerp(0, crossFadeTime, ToolBox.GetEasing(uiSprite.TransitionMode, spriteFadeTimer))
                            : 0.0f;
                        if (alphaMultiplier > 0.0f)
                        {
                            uiSprite.Draw(spriteBatch, rect, previousColor * alphaMultiplier, se, uvOffset: uvOffset);
                        }
                    }
                }

                if (currentSprites != null && currentSprites.Count > 0)
                {
                    bool anyPrevCrossFadeOut = false;
                    if (crossFadeTime > 0.0f && previousSprites != null)
                    {
                        for (int i = 0; i < previousSprites.Count; i++)
                        {
                            if (previousSprites[i].CrossFadeOut) { anyPrevCrossFadeOut = true; break; }
                        }
                    }

                    float spriteFadeTimer = CompSpriteFadeTimer(__instance);
                    float baseAlpha = currentColor.A / 255.0f;
                    Vector2 uvOffset = __instance.UVOffset;
                    bool hasUvOffset = uvOffset.X != 0.0f || uvOffset.Y != 0.0f;
                    SpriteEffects se = __instance.SpriteEffects;

                    for (int i = 0; i < currentSprites.Count; i++)
                    {
                        UISprite uiSprite = currentSprites[i];
                        float alphaMultiplier = crossFadeTime > 0.0f && (uiSprite.CrossFadeIn || anyPrevCrossFadeOut)
                            ? MathUtils.InverseLerp(crossFadeTime, 0, ToolBox.GetEasing(uiSprite.TransitionMode, spriteFadeTimer))
                            : baseAlpha;
                        if (alphaMultiplier > 0.0f)
                        {
                            Vector2 offset = hasUvOffset
                                ? new Vector2(
                                    MathUtils.PositiveModulo((int)-uvOffset.X, uiSprite.Sprite.SourceRect.Width),
                                    MathUtils.PositiveModulo((int)-uvOffset.Y, uiSprite.Sprite.SourceRect.Height))
                                : Vector2.Zero;
                            uiSprite.Draw(spriteBatch, rect, currentColor * alphaMultiplier, se, uvOffset: offset);
                        }
                    }
                }
            }
        }

        if (__instance.GlowOnSelect && state == GUIComponent.ComponentState.Selected)
        {
            GUIStyle.UIGlow.Draw(spriteBatch, rect, __instance.SelectedColor);
        }

        float flashTimer = CompFlashTimer(__instance);
        if (flashTimer > 0.0f)
        {
            float flashDuration = CompFlashDuration(__instance);
            int flashCycleCount = (int)Math.Max(flashDuration, 1);
            float flashCycleDuration = flashDuration / flashCycleCount;

            Rectangle flashRect = rect;
            Vector2 inflate = CompFlashRectInflate(__instance);
            flashRect.Inflate(inflate.X, inflate.Y);

            float flashAlpha = (float)Math.Sin(flashTimer % flashCycleDuration / flashCycleDuration * MathHelper.Pi * 0.8f);
            Color flashColor = CompFlashColor(__instance);

            if (CompUseRectFlash(__instance))
            {
                GUI.DrawRectangle(spriteBatch, flashRect, flashColor * flashAlpha, true);
            }
            else
            {
                GUISprite glow = CompUseCircFlash(__instance) ? GUIStyle.UIGlowCircular : GUIStyle.UIGlow;
                glow.Draw(spriteBatch, flashRect, flashColor * flashAlpha);
            }
        }

        if (__instance.OutlineColor != Color.Transparent)
        {
            GUI.DrawRectangle(spriteBatch, rect, __instance.OutlineColor, false, thickness: __instance.OutlineThickness);
        }

        return false;
    }

    private static Rectangle ComputeSliderRectFast(GUIProgressBar pb, GUIFrame frame, GUIFrame slider, Vector4 padding, float fillAmount)
    {
        Rectangle frameRect = frame.Rect;
        Rectangle sliderArea = new Rectangle(
            frameRect.X + (int)padding.X,
            frameRect.Y + (int)padding.Y,
            (int)(frameRect.Width - padding.X - padding.Z),
            (int)(frameRect.Height - padding.Y - padding.W));

        Vector4 sliceBorderSizes = Vector4.Zero;
        Dictionary<GUIComponent.ComponentState, List<UISprite>>? sliderSprites = slider.sprites;
        if (sliderSprites != null &&
            sliderSprites.TryGetValue(slider.State, out List<UISprite>? stateList) &&
            stateList != null && stateList.Count > 0)
        {
            UISprite? first = stateList[0];
            if (first != null && first.Slice)
            {
                Rectangle[] slices = first.Slices;
                sliceBorderSizes = new Vector4(slices[0].Width, slices[0].Height, slices[8].Width, slices[8].Height);
                sliceBorderSizes *= first.GetSliceBorderScale(sliderArea.Size);
            }
        }

        Rectangle sliderRect = pb.IsHorizontal ?
            new Rectangle(
                sliderArea.X + (int)sliceBorderSizes.X,
                sliderArea.Y,
                (int)Math.Round((sliderArea.Width - sliceBorderSizes.X - sliceBorderSizes.Z) * fillAmount),
                sliderArea.Height)
            :
            new Rectangle(
                sliderArea.X,
                (int)Math.Round(sliderArea.Bottom - (sliderArea.Height - sliceBorderSizes.Y - sliceBorderSizes.W) * fillAmount - sliceBorderSizes.W),
                sliderArea.Width,
                (int)Math.Round((sliderArea.Height - sliceBorderSizes.Y - sliceBorderSizes.W) * fillAmount));

        if (sliderRect.Width < 1) { sliderRect.Width = 1; }
        if (sliderRect.Height < 1) { sliderRect.Height = 1; }
        return sliderRect;
    }

    private static bool Pre_GUIProgressBar_GetSliderRect(
        GUIProgressBar __instance,
        float fillAmount,
        ref Rectangle __result,
        bool __runOriginal)
    {
        if (!__runOriginal || !canFastProgressBar) { return true; }
        GUIComponentStyle? style = __instance.Style;
        if (style == null) { return true; }

        __result = ComputeSliderRectFast(__instance, PbFrame(__instance), PbSlider(__instance), style.Padding, fillAmount);
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool CanSkipProgressBarScissor(
        GUIFrame slider,
        Rectangle sliderRect,
        Rectangle prevScissorRect,
        float barSize,
        out Rectangle clippedScissor)
    {
        clippedScissor = Rectangle.Intersect(prevScissorRect, sliderRect);
        if (!(barSize <= 1.0f) || clippedScissor == prevScissorRect)
        {
            return true;
        }
        return barSize >= 1.0f &&
               sliderRect.Contains(slider.Rect) &&
               !slider.GlowOnSelect &&
               slider.FlashTimer <= 0.0f &&
               slider.OutlineColor == Color.Transparent;
    }

    private static bool TryDrawProgressBarSliderWithoutScissor(
        GUIProgressBar pb,
        GUIFrame slider,
        Rectangle sliderRect,
        SpriteBatch spriteBatch)
    {
        if (slider.GetType() != typeof(GUIFrame) ||
            slider.CountChildren != 0 ||
            slider.GlowOnSelect ||
            slider.FlashTimer > 0.0f ||
            slider.OutlineColor != Color.Transparent ||
            slider.ColorCrossFadeTime > 0.0f ||
            slider.SpriteCrossFadeTime > 0.0f ||
            slider.SpriteEffects != SpriteEffects.None ||
            CompPreviousState(slider) != slider.State)
        {
            return false;
        }

        if (pb.AutoDraw)
        {
            if (!slider.AutoDraw) { return true; }
        }
        else
        {
            slider.AutoDraw = false;
        }

        Color targetColor = CompGetColor(slider, slider.State);
        CompCurrentColor(slider) = targetColor;
        if (targetColor.A == 0) { return true; }

        Rectangle r = slider.Rect;
        if (r.Width <= 0 || r.Height <= 0) { return true; }

        Rectangle clipRect = Rectangle.Intersect(r, sliderRect);
        if (clipRect.Width <= 0 || clipRect.Height <= 0) { return true; }

        Dictionary<GUIComponent.ComponentState, List<UISprite>>? sprites = slider.sprites;
        bool hasAnySprites = false;
        if (sprites != null)
        {
            foreach (List<UISprite> list in sprites.Values)
            {
                if (list != null && list.Count > 0)
                {
                    hasAnySprites = true;
                    break;
                }
            }
        }

        Color drawColor = targetColor * (targetColor.A / 255.0f);
        if (!hasAnySprites)
        {
            GUI.DrawRectangle(spriteBatch, clipRect, drawColor, true);
            if (sprites == null || sprites.Count == 0)
            {
                GUI.DrawRectangle(spriteBatch, clipRect, drawColor, true);
            }
            return true;
        }

        List<UISprite>? currentSprites = ResolveSpritesForState(sprites!, slider.State, slider.FallBackState, slider.Selected);

        if (currentSprites == null || currentSprites.Count == 0)
        {
            return true;
        }

        for (int i = 0; i < currentSprites.Count; i++)
        {
            UISprite uiSprite = currentSprites[i];
            if (uiSprite == null || uiSprite.Slice || uiSprite.Tile || uiSprite.MaintainAspectRatio || uiSprite.Sprite?.Texture == null)
            {
                return false;
            }
        }

        float invW = 1.0f / r.Width;
        float invH = 1.0f / r.Height;
        float tLeft = (clipRect.X - r.X) * invW;
        float tRight = (clipRect.Right - r.X) * invW;
        float tTop = (clipRect.Y - r.Y) * invH;
        float tBottom = (clipRect.Bottom - r.Y) * invH;

        float x0 = clipRect.X;
        float y0 = clipRect.Y;
        float x1 = clipRect.Right;
        float y1 = clipRect.Bottom;

        for (int i = 0; i < currentSprites.Count; i++)
        {
            Sprite sp = currentSprites[i].Sprite;
            Texture2D tex = sp.Texture;
            if (tex.Width <= 0 || tex.Height <= 0) { continue; }
            float texelW = 1.0f / tex.Width;
            float texelH = 1.0f / tex.Height;
            Rectangle src = sp.SourceRect;
            float u0 = src.X * texelW;
            float v0 = src.Y * texelH;
            float u1 = (src.X + src.Width) * texelW;
            float v1 = (src.Y + src.Height) * texelH;

            float cu0 = u0 + (u1 - u0) * tLeft;
            float cu1 = u0 + (u1 - u0) * tRight;
            float cv0 = v0 + (v1 - v0) * tTop;
            float cv1 = v0 + (v1 - v0) * tBottom;

            pbQuadVerts[0] = new VertexPositionColorTexture(new Vector3(x0, y0, 0.0f), drawColor, new Vector2(cu0, cv0));
            pbQuadVerts[1] = new VertexPositionColorTexture(new Vector3(x1, y0, 0.0f), drawColor, new Vector2(cu1, cv0));
            pbQuadVerts[2] = new VertexPositionColorTexture(new Vector3(x0, y1, 0.0f), drawColor, new Vector2(cu0, cv1));
            pbQuadVerts[3] = new VertexPositionColorTexture(new Vector3(x1, y1, 0.0f), drawColor, new Vector2(cu1, cv1));
            spriteBatch.Draw(tex, pbQuadVerts, 0.0f, 1);
        }

        return true;
    }

    private static bool Pre_GUIProgressBar_Draw(
        GUIProgressBar __instance,
        SpriteBatch spriteBatch,
        bool __runOriginal)
    {
        if (!__runOriginal || !canFastProgressBar) { return true; }
        if (!__instance.Visible) { return false; }

        if (__instance.ProgressGetter != null)
        {
            float newSize = MathHelper.Clamp(__instance.ProgressGetter(), 0.0f, 1.0f);
            if (!MathUtils.IsValid(newSize))
            {
                return true;
            }
            __instance.BarSize = newSize;
        }

        GUIComponentStyle? style = __instance.Style;
        if (style == null) { return true; }
        Vector4 padding = style.Padding;

        GUIFrame frame = PbFrame(__instance);
        GUIFrame slider = PbSlider(__instance);
        float barSize = PbBarSize(__instance);
        bool showFrame = PbShowFrame(__instance);
        Rectangle rect = __instance.Rect;

        slider.RectTransform.AbsoluteOffset = new Point((int)padding.X, (int)padding.Y);
        slider.RectTransform.MaxSize = new Point(
            (int)(rect.Width - padding.X + padding.Z),
            (int)(rect.Height - padding.Y + padding.W));
        frame.Visible = showFrame;
        bool drawSlider = barSize > 0.0f;
        slider.Visible = drawSlider;

        if (showFrame)
        {
            if (__instance.AutoDraw) { frame.DrawAuto(spriteBatch); }
            else { frame.DrawManually(spriteBatch); }
        }

        Color currColor = CompGetColor(__instance, __instance.State);
        slider.Color = currColor;

        if (!drawSlider)
        {
            frame.Visible = false;
            slider.Visible = false;
            SkippedPbScissorFlushes++;
            return false;
        }

        Rectangle sliderRect = ComputeSliderRectFast(__instance, frame, slider, padding, barSize);
        if (barSize <= 1.0f && TryDrawProgressBarSliderWithoutScissor(__instance, slider, sliderRect, spriteBatch))
        {
            frame.Visible = false;
            slider.Visible = false;
            SkippedPbScissorFlushes++;
            return false;
        }

        Rectangle prevScissorRect = spriteBatch.GraphicsDevice.ScissorRectangle;
        bool needScissor = !CanSkipProgressBarScissor(slider, sliderRect, prevScissorRect, barSize, out Rectangle clippedScissor);

        if (needScissor)
        {
            spriteBatch.End();
            spriteBatch.GraphicsDevice.ScissorRectangle = clippedScissor;
            spriteBatch.Begin(SpriteSortMode.Deferred, samplerState: GUI.SamplerState, rasterizerState: GameMain.ScissorTestEnable);
        }
        else
        {
            SkippedPbScissorFlushes++;
        }

        if (__instance.AutoDraw) { slider.DrawAuto(spriteBatch); }
        else { slider.DrawManually(spriteBatch); }

        frame.Visible = false;
        slider.Visible = false;

        if (needScissor)
        {
            spriteBatch.End();
            spriteBatch.Begin(SpriteSortMode.Deferred, rasterizerState: GameMain.ScissorTestEnable);
            spriteBatch.GraphicsDevice.ScissorRectangle = prevScissorRect;
        }

        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsChildInsideRect(GUIComponent child, Rectangle contentRect, bool isHorizontal)
    {
        Rectangle cr = child.Rect;
        if (isHorizontal)
        {
            return cr.Right >= contentRect.X && cr.X <= contentRect.Right;
        }
        return cr.Bottom >= contentRect.Y && cr.Y <= contentRect.Bottom;
    }

    private static bool AreAllVisibleSubtreeRectsInside(GUIComponent comp, Rectangle contentRect, int depth)
    {
        if (!comp.Visible) { return true; }
        if (depth > 8) { return false; }

        Rectangle cr = comp.Rect;
        if (!contentRect.Contains(cr)) { return false; }
        if (comp.FlashTimer > 0.0f) { return false; }
        if (comp.GlowOnSelect && comp.State == GUIComponent.ComponentState.Selected) { return false; }
        if (comp is GUICustomComponent) { return false; }
        if (comp is GUITextBlock tb && (tb.TextOffset != Vector2.Zero || (!tb.OverflowClip && (tb.TextSize.X > cr.Width || tb.TextSize.Y > cr.Height)))) { return false; }
        if (comp is GUIImage img)
        {
            if (img.Rotation != 0.0f) { return false; }
            if (GuiImageScaleToFit(img) == GUIImage.ScalingMode.None && img.Sprite != null)
            {
                Rectangle sr = img.SourceRect;
                if (sr == Rectangle.Empty) { sr = img.Sprite.SourceRect; }
                if (sr.Width * img.Scale > cr.Width || sr.Height * img.Scale > cr.Height) { return false; }
            }
        }
        if (comp is GUIListBox nestedLb) { return nestedLb.HideChildrenOutsideFrame; }

        List<RectTransform>? children = RectTransformChildren(comp.RectTransform);
        if (children != null)
        {
            for (int i = 0; i < children.Count; i++)
            {
                GUIComponent? child = children[i].GUIComponent;
                if (child != null && !AreAllVisibleSubtreeRectsInside(child, contentRect, depth + 1))
                {
                    return false;
                }
            }
        }
        return true;
    }

    private static bool Pre_GUIListBox_Draw(
        GUIListBox __instance,
        SpriteBatch spriteBatch,
        bool __runOriginal)
    {
        if (!__runOriginal || !canFastListBoxDraw) { return true; }
        if (!__instance.Visible) { return false; }

        __instance.ContentBackground.DrawManually(spriteBatch, alsoChildren: false);

        GUIFrame content = __instance.Content;
        List<RectTransform> childRects = RectTransformChildren(content.RectTransform);
        int childCount = childRects.Count;

        GUIComponent? draggedElement = ListBoxDraggedElement(__instance);
        GUIListBox.DragMode dragMode = ListBoxDragMode(__instance);
        bool dragOutside = dragMode is GUIListBox.DragMode.DragOutsideBox or GUIListBox.DragMode.DragOutsideBoxWithoutRepositioning;
        bool drawDraggedPlaceholder = draggedElement != null && dragOutside && __instance.HideDraggedElement;

        Rectangle contentRect = content.Rect;
        bool isHorizontal = __instance.ScrollBar.IsHorizontal;

        int firstDrawableIdx = -1;
        for (int idx = 0; idx < childCount; idx++)
        {
            GUIComponent? child = childRects[idx].GUIComponent;
            if (child == null || !child.Visible) { continue; }
            if (child == draggedElement && dragOutside) { continue; }
            if (!IsChildInsideRect(child, contentRect, isHorizontal)) { continue; }
            firstDrawableIdx = idx;
            break;
        }

        bool hasContentToDraw = firstDrawableIdx >= 0 || drawDraggedPlaceholder;
        Rectangle prevScissorRect = spriteBatch.GraphicsDevice.ScissorRectangle;
        Rectangle clippedScissor = Rectangle.Intersect(prevScissorRect, contentRect);
        bool useScissor = __instance.HideChildrenOutsideFrame && childCount > 0 && hasContentToDraw && clippedScissor != prevScissorRect;

        if (useScissor &&
            __instance.ScrollBar.BarSize >= 1.0f &&
            __instance.ScrollBar.UnclampedBarSize >= 1.0f &&
            !drawDraggedPlaceholder &&
            draggedElement == null)
        {
            bool allInside = true;
            for (int idx = firstDrawableIdx; idx < childCount; idx++)
            {
                GUIComponent? child = childRects[idx].GUIComponent;
                if (child == null || !child.Visible) { continue; }
                if (!AreAllVisibleSubtreeRectsInside(child, contentRect, 0))
                {
                    allInside = false;
                    break;
                }
            }
            if (allInside)
            {
                useScissor = false;
            }
        }

        if (__instance.HideChildrenOutsideFrame && childCount > 0 && !useScissor)
        {
            SkippedLbScissorFlushes++;
        }

        if (useScissor)
        {
            spriteBatch.End();
            spriteBatch.GraphicsDevice.ScissorRectangle = clippedScissor;
            spriteBatch.Begin(SpriteSortMode.Deferred, samplerState: GUI.SamplerState, rasterizerState: GameMain.ScissorTestEnable);
        }

        if (firstDrawableIdx >= 0)
        {
            int lastVisible = 0;
            int drawnCount = 0;
            for (int idx = firstDrawableIdx; idx < childCount; idx++)
            {
                GUIComponent? child = childRects[idx].GUIComponent;
                if (child == null || !child.Visible) { continue; }
                if (child == draggedElement && dragOutside) { continue; }
                if (!IsChildInsideRect(child, contentRect, isHorizontal))
                {
                    if (lastVisible > 0) { break; }
                    continue;
                }
                lastVisible = drawnCount;
                child.DrawManually(spriteBatch, alsoChildren: true, recursive: true);
                drawnCount++;
            }
        }

        if (drawDraggedPlaceholder && draggedElement != null)
        {
            Rectangle drawRect = draggedElement.Rect;
            int draggedElementIndex = content.GetChildIndex(draggedElement);
            ListBoxCalcOffsets(__instance, (index, point) =>
            {
                if (draggedElementIndex == index)
                {
                    drawRect.Location = content.Rect.Location + point;
                }
            });
            GUI.DrawRectangle(spriteBatch, drawRect, Color.White * 0.5f, thickness: 2f);
        }

        if (useScissor)
        {
            spriteBatch.End();
            spriteBatch.GraphicsDevice.ScissorRectangle = prevScissorRect;
            spriteBatch.Begin(SpriteSortMode.Deferred, samplerState: GUI.SamplerState, rasterizerState: GameMain.ScissorTestEnable);
        }

        if (draggedElement != null && dragOutside && !__instance.HideDraggedElement)
        {
            draggedElement.DrawManually(spriteBatch, alsoChildren: true, recursive: true);
        }

        if (__instance.ScrollBarVisible)
        {
            __instance.ScrollBar.DrawManually(spriteBatch, alsoChildren: true, recursive: true);
        }

        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ScalableFont.GlyphData[]? GetAsciiGlyphTable(ScalableFont font)
    {
        ConditionalWeakTable<ScalableFont, FontAsciiCache>? table = fontAsciiCaches;
        if (table == null) { return null; }

        Dictionary<uint, ScalableFont.GlyphData> texCoords = FontTexCoords(font);
        List<Texture2D> textures = FontTextures(font);
        uint curSize = FontSizeField(font);
        int curCount = texCoords.Count;
        Texture2D? firstTex = textures.Count > 0 ? textures[0] : null;

        FontAsciiCache cache = table.GetOrCreateValue(font);
        if (cache.CachedTexCoordsCount == curCount &&
            cache.CachedSize == curSize &&
            ReferenceEquals(cache.CachedFirstTex, firstTex))
        {
            return cache.Glyphs;
        }

        const uint DEFAULT_INDEX = 0x25A1;
        if (!texCoords.TryGetValue(DEFAULT_INDEX, out ScalableFont.GlyphData defaultGlyph))
        {
            defaultGlyph = new ScalableFont.GlyphData(TexIndex: -1);
        }

        ScalableFont.GlyphData[] glyphs = cache.Glyphs;
        for (uint c = 0; c < 128u; c++)
        {
            glyphs[c] = texCoords.TryGetValue(c, out ScalableFont.GlyphData gd) ? gd : defaultGlyph;
        }

        cache.CachedSize = curSize;
        cache.CachedTexCoordsCount = curCount;
        cache.CachedFirstTex = firstTex;
        return glyphs;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static string ApplyUpperCaseFast(ScalableFont font, string text, ForceUpperCase forceUpperCase)
    {
        bool shouldUpper = forceUpperCase switch
        {
            ForceUpperCase.Inherit => font.ForceUpperCase,
            ForceUpperCase.Yes => true,
            _ => false
        };
        if (!shouldUpper || string.IsNullOrEmpty(text))
        {
            return text;
        }

        int len = text.Length;
        for (int i = 0; i < len; i++)
        {
            char c = text[i];
            if (c >= 128 || (uint)(c - 'a') <= ('z' - 'a'))
            {
                return text.ToUpperInvariant();
            }
        }
        return text;
    }

    private static bool Pre_ScalableFont_ApplyUpperCase(
        ScalableFont __instance,
        string text,
        ForceUpperCase forceUpperCase,
        ref string __result,
        bool __runOriginal)
    {
        if (!__runOriginal || !canFastScalableFont) { return true; }
        __result = ApplyUpperCaseFast(__instance, text, forceUpperCase);
        return false;
    }

    private static bool Pre_ScalableFont_GetGlyphData(
        ScalableFont __instance,
        uint charIndex,
        ref ScalableFont.GlyphData __result,
        bool __runOriginal)
    {
        if (!__runOriginal || !canFastScalableFont || charIndex >= 128u) { return true; }
        ScalableFont.GlyphData[]? glyphs = GetAsciiGlyphTable(__instance);
        if (glyphs == null) { return true; }

        __result = glyphs[charIndex];
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ScalableFont.GlyphData LookupGlyph(Dictionary<uint, ScalableFont.GlyphData> texCoords, ScalableFont.GlyphData[]? ascii, uint charIndex)
    {
        if (ascii != null && charIndex < 128u)
        {
            return ascii[charIndex];
        }
        const uint DEFAULT_INDEX = 0x25A1;
        if (texCoords.TryGetValue(charIndex, out ScalableFont.GlyphData gd) ||
            texCoords.TryGetValue(DEFAULT_INDEX, out gd))
        {
            return gd;
        }
        return new ScalableFont.GlyphData(TexIndex: -1);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static bool Pre_ScalableFont_MeasureString(
        ScalableFont __instance,
        string? text,
        bool removeExtraSpacing,
        ref Vector2 __result,
        bool __runOriginal)
    {
        if (!__runOriginal || !canFastScalableFont) { return true; }
        if (text == null)
        {
            __result = Vector2.Zero;
            return false;
        }

        float lineHeight = __instance.LineHeight;
        Vector2 retVal = new Vector2(0.0f, removeExtraSpacing ? FontBaseHeight(__instance) : lineHeight);

        if (__instance.DynamicLoading)
        {
            GraphicsDevice? gd = FontGraphicsDevice(__instance);
            if (gd != null) { FontDynamicRenderAtlasStr(__instance, gd, text); }
        }

        ScalableFont.GlyphData[]? ascii = GetAsciiGlyphTable(__instance);
        Dictionary<uint, ScalableFont.GlyphData> texCoords = FontTexCoords(__instance);
        ScalableFont? iconFont = FontIconFont(__instance);

        float currentLineX = 0.0f;
        int len = text.Length;
        for (int i = 0; i < len; i++)
        {
            char ch = text[i];
            if (ch == '\n')
            {
                currentLineX = 0.0f;
                retVal.Y += lineHeight;
                continue;
            }

            if (ch < 128 && ascii != null)
            {
                currentLineX += ascii[ch].Advance;
            }
            else
            {
                uint charIndex = ch;
                if (iconFont != null && charIndex >= 0xE000u && charIndex <= 0xF8FFu)
                {
                    ScalableFont.GlyphData iconGd = LookupGlyph(FontTexCoords(iconFont), GetAsciiGlyphTable(iconFont), charIndex);
                    currentLineX += iconGd.Advance * (lineHeight / iconFont.LineHeight);
                }
                else
                {
                    currentLineX += LookupGlyph(texCoords, ascii, charIndex).Advance;
                }
            }

            if (currentLineX > retVal.X) { retVal.X = currentLineX; }
        }

        FastFontAsciiCalls++;
        __result = retVal;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static bool Pre_ScalableFont_DrawStringSimple(
        ScalableFont __instance,
        SpriteBatch sb,
        string text,
        Vector2 position,
        Color color,
        ForceUpperCase forceUpperCase,
        bool italics,
        Strikethrough? strikethrough,
        bool __runOriginal)
    {
        if (!__runOriginal || !canFastScalableFont) { return true; }

        List<Texture2D> textures = FontTextures(__instance);
        if (textures.Count == 0 && !__instance.DynamicLoading) { return false; }

        text = ApplyUpperCaseFast(__instance, text, forceUpperCase);
        if (__instance.DynamicLoading)
        {
            GraphicsDevice? gd = FontGraphicsDevice(__instance);
            if (gd != null) { FontDynamicRenderAtlasStr(__instance, gd, text); }
        }

        VertexPositionColorTexture[] quadVertices = FontQuadVertices(null);
        quadVertices[0].Color = color;
        quadVertices[1].Color = color;
        quadVertices[2].Color = color;
        quadVertices[3].Color = color;

        ScalableFont.GlyphData[]? ascii = GetAsciiGlyphTable(__instance);
        Dictionary<uint, ScalableFont.GlyphData> texCoords = FontTexCoords(__instance);
        ScalableFont? iconFont = FontIconFont(__instance);
        float lineHeight = __instance.LineHeight;
        bool hasStrike = strikethrough.HasValue;

        Vector2 strikeStart = position;
        Vector2 strikeEnd = position;
        Vector2 currentPos = position;

        int len = text.Length;
        for (int i = 0; i < len; i++)
        {
            char ch = text[i];
            bool isNewLine = ch == '\n';
            if (isNewLine)
            {
                currentPos.X = position.X;
                currentPos.Y += lineHeight;
            }
            else
            {
                ScalableFont.GlyphData gd;
                if (ch < 128 && ascii != null)
                {
                    gd = ascii[ch];
                }
                else
                {
                    gd = LookupGlyph(texCoords, ascii, ch);
                }

                float advance = gd.Advance;
                if (gd.TexIndex >= 0)
                {
                    __instance.DrawChar(sb, italics, gd, currentPos);
                }
                else if (iconFont != null && ch >= 0xE000 && ch <= 0xF8FF)
                {
                    ScalableFont.GlyphData iconGlyph = LookupGlyph(FontTexCoords(iconFont), GetAsciiGlyphTable(iconFont), ch);
                    float scale = lineHeight / iconFont.LineHeight;
                    iconFont.DrawChar(sb, italics, iconGlyph, currentPos, scale);
                    advance = iconGlyph.Advance * scale;
                }

                currentPos.X += advance;
            }

            if (!hasStrike) { continue; }
            if (!isNewLine) { strikeEnd = currentPos; }
            if (isNewLine || i == len - 1) { strikethrough!.Value.Draw(sb, lineHeight, color, strikeStart, strikeEnd); }
            if (isNewLine) { strikeStart = strikeEnd = currentPos; }
        }

        FastFontAsciiCalls++;
        return false;
    }

    private static bool Pre_Ragdoll_GetDepthOffset(
        Ragdoll __instance,
        ref float __result,
        bool __runOriginal)
    {
        if (!__runOriginal || !canFastRagdollDepth) { return true; }
        Character? c = RagdollCharacter(__instance);
        if (c != null && c.SelectedItem == null && c.SelectedSecondaryItem == null)
        {
            FastRagdollDepthExits++;
            __result = 0.0f;
            return false;
        }
        return true;
    }

    private static void DrawLimbJointsNoAlloc(LimbJoint[]? joints, SpriteBatch spriteBatch)
    {
        if (canSkipEmptyLimbJointDraw || joints == null) { return; }
        for (int i = 0; i < joints.Length; i++)
        {
            joints[i].Draw(spriteBatch);
        }
    }

    private static void UpdateLimbJointDeformationsNoAlloc(LimbJoint[]? joints, float deltaTime)
    {
        if (joints == null) { return; }
        for (int i = 0; i < joints.Length; i++)
        {
            LimbJoint j = joints[i];
            if (j.LimbA.ActiveDeformations.Count == 0 || j.LimbB.ActiveDeformations.Count == 0) { continue; }
            j.UpdateDeformations(deltaTime);
        }
    }

    private static IEnumerable<CodeInstruction> TranspileLimbJointsForEach(
        IEnumerable<CodeInstruction> instructions,
        string helperName,
        Type arg1Type,
        out bool applied)
    {
        applied = false;
        var list = new List<CodeInstruction>(instructions);
        FieldInfo? fLimbJoints = typeof(Ragdoll).GetField(nameof(Ragdoll.LimbJoints), AF);
        MethodInfo? mHelper = typeof(ClientDrawCoreOpt).GetMethod(helperName, AF);
        if (fLimbJoints == null || mHelper == null) { return list; }

        FieldInfo? dcArgField = null;
        if (list.Count >= 6 &&
            list[0].opcode == OpCodes.Newobj &&
            list[0].operand is ConstructorInfo dcCtor &&
            dcCtor.DeclaringType?.Name.Contains("DisplayClass", StringComparison.Ordinal) == true &&
            list[1].opcode == OpCodes.Stloc_0 &&
            list[2].opcode == OpCodes.Ldloc_0 &&
            list[3].opcode == OpCodes.Ldarg_1 &&
            list[4].opcode == OpCodes.Stfld &&
            list[4].operand is FieldInfo argField &&
            argField.FieldType == arg1Type)
        {
            dcArgField = argField;
        }

        bool replacedForEach = false;
        for (int i = 0; i <= list.Count - 6; i++)
        {
            if (list[i].opcode == OpCodes.Ldarg_0 &&
                list[i + 1].opcode == OpCodes.Ldfld && Equals(list[i + 1].operand, fLimbJoints) &&
                list[i + 3].opcode == OpCodes.Ldftn &&
                list[i + 4].opcode == OpCodes.Newobj &&
                list[i + 5].opcode == OpCodes.Call &&
                list[i + 5].operand is MethodInfo mi && mi.Name == "ForEach")
            {
                var replacement = new[]
                {
                    new CodeInstruction(OpCodes.Ldarg_0),
                    new CodeInstruction(OpCodes.Ldfld, fLimbJoints),
                    new CodeInstruction(OpCodes.Ldarg_1),
                    new CodeInstruction(OpCodes.Call, mHelper)
                };
                replacement[0].labels.AddRange(list[i].labels);
                list.RemoveRange(i, 6);
                list.InsertRange(i, replacement);
                replacedForEach = true;
                break;
            }
        }

        if (replacedForEach && dcArgField != null)
        {
            bool safeToEliminate = true;
            for (int i = 5; i < list.Count; i++)
            {
                if (list[i].opcode == OpCodes.Ldloc_0)
                {
                    if (i + 1 >= list.Count || list[i + 1].opcode != OpCodes.Ldfld || !Equals(list[i + 1].operand, dcArgField))
                    {
                        safeToEliminate = false;
                        break;
                    }
                }
                else if (list[i].opcode == OpCodes.Ldloca_S || list[i].opcode == OpCodes.Ldloca || list[i].opcode == OpCodes.Stloc_0)
                {
                    safeToEliminate = false;
                    break;
                }
            }

            if (safeToEliminate)
            {
                for (int i = 0; i < 5; i++)
                {
                    list[i].opcode = OpCodes.Nop;
                    list[i].operand = null;
                }
                for (int i = 5; i < list.Count - 1; i++)
                {
                    if (list[i].opcode == OpCodes.Ldloc_0 && list[i + 1].opcode == OpCodes.Ldfld && Equals(list[i + 1].operand, dcArgField))
                    {
                        list[i].opcode = OpCodes.Ldarg_1;
                        list[i].operand = null;
                        list[i + 1].opcode = OpCodes.Nop;
                        list[i + 1].operand = null;
                    }
                }
            }
        }

        applied = replacedForEach;
        return list;
    }

    private static IEnumerable<CodeInstruction> Transpile_Ragdoll_Draw(IEnumerable<CodeInstruction> instructions) =>
        TranspileLimbJointsForEach(instructions, nameof(DrawLimbJointsNoAlloc), typeof(SpriteBatch), out ragdollDrawTranspilerApplied);

    private static IEnumerable<CodeInstruction> Transpile_Ragdoll_UpdateProjSpecific(IEnumerable<CodeInstruction> instructions) =>
        TranspileLimbJointsForEach(instructions, nameof(UpdateLimbJointDeformationsNoAlloc), typeof(float), out ragdollUpdateTranspilerApplied);

    private static bool Pre_Limb_get_ActiveWearingItems(
        Limb __instance,
        ref IEnumerable<WearableSprite> __result,
        bool __runOriginal)
    {
        if (!__runOriginal || !canFastLimbWearables) { return true; }
        List<WearableSprite> list = __instance.WearingItems;
        int count = list.Count;
        if (count == 0)
        {
            FastLimbWearableHits++;
            __result = Enumerable.Empty<WearableSprite>();
            return false;
        }
        for (int i = 0; i < count; i++)
        {
            if (!list[i].IsActive) { return true; }
        }
        FastLimbWearableHits++;
        __result = list;
        return false;
    }

    private static float GetHerpesStrengthIfNeeded(Limb limb)
    {
        if (limb.HerpesSprite == null) { return 0.0f; }
        return LimbCharacter(limb).CharacterHealth.GetAfflictionStrengthByType(AfflictionPrefab.SpaceHerpesType);
    }

    private static bool HasAnyDeformation(List<SpriteDeformation>? list)
        => list != null && list.Count > 0;

    private static bool HasAnyIdentifier(IReadOnlyCollection<Identifier>? col)
        => col != null && col.Count > 0;

    private static WearableSprite? FindOnlyDrawableWearable(Limb limb)
    {
        List<WearableSprite> list = limb.WearingItems;
        int count = list.Count;
        for (int i = 0; i < count; i++)
        {
            WearableSprite w = list[i];
            if (w.IsActive && w.HideOtherWearables) { return w; }
        }
        return null;
    }

    private static WearableSprite? FindAlphaClipper(Limb limb)
    {
        List<WearableSprite> list = limb.WearingItems;
        int count = list.Count;
        for (int i = 0; i < count; i++)
        {
            WearableSprite w = list[i];
            if (w.IsActive && w.AlphaClipOtherWearables) { return w; }
        }
        return null;
    }

    private static int CountActiveWearingItems(Limb limb)
    {
        List<WearableSprite> list = limb.WearingItems;
        int count = list.Count;
        int active = 0;
        for (int i = 0; i < count; i++)
        {
            if (list[i].IsActive) { active++; }
        }
        return active;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void SetCachedFloatParam(Dictionary<string, object> dict, string key, float value)
    {
        if (dict.TryGetValue(key, out object? existing) && existing is float f && f == value)
        {
            return;
        }
        dict[key] = value == 1.0f ? BoxedOneFloat : (object)value;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void SetCachedRefParam(Dictionary<string, object> dict, string key, object value)
    {
        if (!dict.TryGetValue(key, out object? existing) || !ReferenceEquals(existing, value))
        {
            dict[key] = value;
        }
    }

    internal static void PrepareTintEffectParams(Limb limb, SpriteBatch spriteBatch, bool drawHuskSprite)
    {
        Texture2D baseTex = limb.Sprite.Texture;
        Texture2D maskTex = limb.TintMask.Texture;
        Texture2D cutoffTex;
        float ratio;
        Sprite? huskMask = drawHuskSprite ? limb.HuskMask : null;
        if (huskMask != null)
        {
            cutoffTex = huskMask.Texture;
            ratio = (float)baseTex.Width / (float)cutoffTex.Width;
        }
        else
        {
            cutoffTex = GUI.WhiteTexture;
            ratio = 1.0f;
        }

        float threshold = limb.TintHighlightThreshold;
        float mult = limb.TintHighlightMultiplier;
        var key = new TintParamsKey(
            baseTex,
            maskTex,
            cutoffTex,
            BitConverter.SingleToInt32Bits(ratio),
            BitConverter.SingleToInt32Bits(threshold),
            BitConverter.SingleToInt32Bits(mult));

        SpriteBatch.EffectWithParams ep;
        if (tintParamsIntern.TryGetValue(key, out Dictionary<string, object>? canonical))
        {
            ep = new SpriteBatch.EffectWithParams(GameMain.GameScreen.ThresholdTintEffect, canonical);
        }
        else if (tintParamsIntern.Count < MaxTintParamsInternEntries)
        {
            canonical = new Dictionary<string, object>(6)
            {
                ["xBaseTexture"] = baseTex,
                ["xTintMaskTexture"] = maskTex,
                ["xCutoffTexture"] = cutoffTex,
                ["baseToCutoffSizeRatio"] = ratio == 1.0f ? BoxedOneFloat : (object)ratio,
                ["highlightThreshold"] = threshold == 1.0f ? BoxedOneFloat : (object)threshold,
                ["highlightMultiplier"] = mult == 1.0f ? BoxedOneFloat : (object)mult
            };
            tintParamsIntern[key] = canonical;
            ep = new SpriteBatch.EffectWithParams(GameMain.GameScreen.ThresholdTintEffect, canonical);
        }
        else
        {
            ref SpriteBatch.EffectWithParams limbEp = ref LimbTintEffectParams(limb);
            limbEp.Effect ??= GameMain.GameScreen.ThresholdTintEffect;
            Dictionary<string, object> parameters = limbEp.Params ??= new Dictionary<string, object>(6);
            SetCachedRefParam(parameters, "xBaseTexture", baseTex);
            SetCachedRefParam(parameters, "xTintMaskTexture", maskTex);
            SetCachedRefParam(parameters, "xCutoffTexture", cutoffTex);
            SetCachedFloatParam(parameters, "baseToCutoffSizeRatio", ratio);
            SetCachedFloatParam(parameters, "highlightThreshold", threshold);
            SetCachedFloatParam(parameters, "highlightMultiplier", mult);
            ep = limbEp;
        }

        ZeroBoxLimbTintCalls++;
        spriteBatch.SwapEffect(ep);
    }

    internal static void PrepareHuskEffectParams(SpriteBatch spriteBatch)
    {
        Texture2D white = GUI.WhiteTexture;
        Dictionary<string, object>? canonical = huskParamsIntern;
        if (canonical == null || !ReferenceEquals(white, huskParamsWhiteTex))
        {
            canonical = new Dictionary<string, object>(2)
            {
                ["xCutoffTexture"] = white,
                ["baseToCutoffSizeRatio"] = BoxedOneFloat
            };
            huskParamsIntern = canonical;
            huskParamsWhiteTex = white;
        }
        ZeroBoxLimbTintCalls++;
        spriteBatch.SwapEffect(new SpriteBatch.EffectWithParams(GameMain.GameScreen.ThresholdTintEffect, canonical));
    }

    private static IEnumerable<CodeInstruction> Transpile_Limb_Draw(IEnumerable<CodeInstruction> instructions)
    {
        var list = new List<CodeInstruction>(instructions);
        FieldInfo? fChar = typeof(Limb).GetField("character", AF);
        FieldInfo? fHerpesType = typeof(AfflictionPrefab).GetField(nameof(AfflictionPrefab.SpaceHerpesType), AF);
        FieldInfo? fTintParams = typeof(Limb).GetField("tintEffectParams", AF);
        FieldInfo? fHuskParams = typeof(Limb).GetField("huskSpriteParams", AF);
        MethodInfo? mGetHerpes = typeof(ClientDrawCoreOpt).GetMethod(nameof(GetHerpesStrengthIfNeeded), AF);
        MethodInfo? mHasAnyDef = typeof(ClientDrawCoreOpt).GetMethod(nameof(HasAnyDeformation), AF);
        MethodInfo? mHasAnyId = typeof(ClientDrawCoreOpt).GetMethod(nameof(HasAnyIdentifier), AF);
        MethodInfo? mFindOnly = typeof(ClientDrawCoreOpt).GetMethod(nameof(FindOnlyDrawableWearable), AF);
        MethodInfo? mCountActive = typeof(ClientDrawCoreOpt).GetMethod(nameof(CountActiveWearingItems), AF);
        MethodInfo? mPrepareTint = typeof(ClientDrawCoreOpt).GetMethod(nameof(PrepareTintEffectParams), AF);
        MethodInfo? mPrepareHusk = typeof(ClientDrawCoreOpt).GetMethod(nameof(PrepareHuskEffectParams), AF);
        MethodInfo? mGetActiveWear = typeof(Limb).GetProperty(nameof(Limb.ActiveWearingItems), AF)?.GetGetMethod(true);
        MethodInfo? mGetActiveDefs = typeof(Limb).GetProperty(nameof(Limb.ActiveDeformations), AF)?.GetGetMethod(true);
        MethodInfo? mGetCanBeHidden = typeof(WearableSprite).GetProperty(nameof(WearableSprite.CanBeHiddenByItem), AF)?.GetGetMethod(true);
        MethodInfo? mGetHuskMask = typeof(Limb).GetProperty(nameof(Limb.HuskMask), AF)?.GetGetMethod(true);
        MethodInfo? mSwapEffectWithParams = typeof(SpriteBatch).GetMethod(
            nameof(SpriteBatch.SwapEffect),
            AF,
            null,
            new[] { typeof(SpriteBatch.EffectWithParams) },
            null);

        if (fChar == null || fHerpesType == null || mGetHerpes == null || mHasAnyDef == null ||
            mHasAnyId == null || mFindOnly == null || mCountActive == null || mGetActiveWear == null ||
            mGetActiveDefs == null || mGetCanBeHidden == null)
        {
            return list;
        }

        int patches = 0;

        for (int i = 0; i <= list.Count - 6; i++)
        {
            if (list[i].opcode == OpCodes.Ldarg_0 &&
                list[i + 1].opcode == OpCodes.Ldfld && Equals(list[i + 1].operand, fChar) &&
                list[i + 3].opcode == OpCodes.Ldsfld && Equals(list[i + 3].operand, fHerpesType) &&
                list[i + 5].operand is MethodInfo mi && mi.Name == nameof(CharacterHealth.GetAfflictionStrengthByType))
            {
                var rep = new[]
                {
                    new CodeInstruction(OpCodes.Ldarg_0),
                    new CodeInstruction(OpCodes.Call, mGetHerpes)
                };
                rep[0].labels.AddRange(list[i].labels);
                list.RemoveRange(i, 6);
                list.InsertRange(i, rep);
                patches++;
                break;
            }
        }

        for (int i = 0; i <= list.Count - 2; i++)
        {
            if (list[i].Calls(mGetActiveDefs) &&
                list[i + 1].opcode == OpCodes.Call &&
                list[i + 1].operand is MethodInfo mi && mi.DeclaringType == typeof(Enumerable) && mi.Name == nameof(Enumerable.Any))
            {
                list[i + 1].operand = mHasAnyDef;
                patches++;
            }
        }

        for (int i = 0; i <= list.Count - 12; i++)
        {
            if (list[i].opcode == OpCodes.Ldarg_0 &&
                list[i + 1].Calls(mGetActiveWear) &&
                list[i + 11].opcode == OpCodes.Call &&
                list[i + 11].operand is MethodInfo mi && mi.DeclaringType == typeof(Enumerable) && mi.Name == nameof(Enumerable.FirstOrDefault))
            {
                var rep = new[]
                {
                    new CodeInstruction(OpCodes.Ldarg_0),
                    new CodeInstruction(OpCodes.Call, mFindOnly)
                };
                rep[0].labels.AddRange(list[i].labels);
                list.RemoveRange(i, 12);
                list.InsertRange(i, rep);
                patches++;
                break;
            }
        }

        for (int i = 0; i <= list.Count - 2; i++)
        {
            if (list[i].Calls(mGetCanBeHidden) &&
                list[i + 1].opcode == OpCodes.Call &&
                list[i + 1].operand is MethodInfo mi && mi.DeclaringType == typeof(Enumerable) && mi.Name == nameof(Enumerable.Any))
            {
                list[i + 1].operand = mHasAnyId;
                patches++;
            }
        }

        for (int i = 0; i <= list.Count - 2; i++)
        {
            if (list[i].Calls(mGetActiveWear) &&
                list[i + 1].opcode == OpCodes.Call &&
                list[i + 1].operand is MethodInfo mi && mi.DeclaringType == typeof(Enumerable) && mi.Name == nameof(Enumerable.Count))
            {
                list[i].opcode = OpCodes.Call;
                list[i].operand = mCountActive;
                list.RemoveAt(i + 1);
                patches++;
                break;
            }
        }

        if (fTintParams != null && mPrepareTint != null && mGetHuskMask != null && mSwapEffectWithParams != null)
        {
            for (int i = 0; i < list.Count - 20; i++)
            {
                if (list[i].opcode == OpCodes.Ldarg_0 &&
                    list[i + 1].opcode == OpCodes.Ldflda && Equals(list[i + 1].operand, fTintParams))
                {
                    int endIdx = -1;
                    CodeInstruction? ldDrawHusk = null;
                    int limit = Math.Min(list.Count, i + 120);
                    for (int k = i + 2; k < limit; k++)
                    {
                        if (ldDrawHusk == null &&
                            k >= i + 5 &&
                            list[k].Calls(mGetHuskMask) &&
                            list[k - 1].opcode == OpCodes.Ldarg_0 &&
                            (list[k - 2].opcode == OpCodes.Brfalse || list[k - 2].opcode == OpCodes.Brfalse_S))
                        {
                            ldDrawHusk = new CodeInstruction(list[k - 3].opcode, list[k - 3].operand);
                        }
                        if (list[k].Calls(mSwapEffectWithParams))
                        {
                            endIdx = k;
                            break;
                        }
                    }

                    if (endIdx > i && ldDrawHusk != null)
                    {
                        var rep = new[]
                        {
                            new CodeInstruction(OpCodes.Ldarg_0),
                            new CodeInstruction(OpCodes.Ldarg_1),
                            ldDrawHusk,
                            new CodeInstruction(OpCodes.Call, mPrepareTint)
                        };
                        rep[0].labels.AddRange(list[i].labels);
                        list.RemoveRange(i, endIdx - i + 1);
                        list.InsertRange(i, rep);
                        LimbTintTranspilerApplied = true;
                        patches++;
                        break;
                    }
                }
            }
        }

        if (fHuskParams != null && mPrepareHusk != null && mSwapEffectWithParams != null)
        {
            for (int i = 0; i < list.Count - 15; i++)
            {
                if (list[i].opcode == OpCodes.Ldarg_0 &&
                    list[i + 1].opcode == OpCodes.Ldflda && Equals(list[i + 1].operand, fHuskParams))
                {
                    int endIdx = -1;
                    int limit = Math.Min(list.Count, i + 60);
                    for (int k = i + 2; k < limit; k++)
                    {
                        if (list[k].Calls(mSwapEffectWithParams))
                        {
                            endIdx = k;
                            break;
                        }
                    }

                    if (endIdx > i)
                    {
                        var rep = new[]
                        {
                            new CodeInstruction(OpCodes.Ldarg_1),
                            new CodeInstruction(OpCodes.Call, mPrepareHusk)
                        };
                        rep[0].labels.AddRange(list[i].labels);
                        list.RemoveRange(i, endIdx - i + 1);
                        list.InsertRange(i, rep);
                        patches++;
                        break;
                    }
                }
            }
        }

        MethodInfo? mGetDeform = typeof(SpriteDeformation).GetMethod(
            nameof(SpriteDeformation.GetDeformation),
            AF,
            null,
            new[] { typeof(IEnumerable<SpriteDeformation>), typeof(Vector2), typeof(bool), typeof(bool) },
            null);
        MethodInfo? mGetCachedLimbDeform = typeof(ClientDrawCoreOpt).GetMethod(nameof(GetCachedLimbDeformation), AF);
        if (mGetDeform != null && mGetCachedLimbDeform != null)
        {
            int deformCalls = 0;
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i].Calls(mGetDeform))
                {
                    var ldThis = new CodeInstruction(OpCodes.Ldarg_0);
                    ldThis.labels.AddRange(list[i].labels);
                    list[i].labels.Clear();
                    list[i].opcode = OpCodes.Call;
                    list[i].operand = mGetCachedLimbDeform;
                    list.Insert(i, ldThis);
                    i++;
                    deformCalls++;
                    patches++;
                }
            }
            LimbDeformCacheTranspilerApplied = deformCalls >= 2;
        }

        MethodInfo? mBodyUpdateDrawPos = typeof(PhysicsBody).GetMethod(
            nameof(PhysicsBody.UpdateDrawPosition),
            AF,
            null,
            new[] { typeof(bool) },
            null);
        MethodInfo? mUpdateLimbPosFast = typeof(ClientDrawCoreOpt).GetMethod(nameof(UpdateLimbDrawPositionIfNeeded), AF);
        MethodInfo? mBodyDrawSpriteOrig = typeof(PhysicsBody).GetMethod(
            nameof(PhysicsBody.Draw),
            AF,
            null,
            new[] { typeof(SpriteBatch), typeof(Sprite), typeof(Color), typeof(float?), typeof(float), typeof(bool), typeof(bool), typeof(Vector2?) },
            null);
        MethodInfo? mBodyDrawDeformOrig = typeof(PhysicsBody).GetMethod(
            nameof(PhysicsBody.Draw),
            AF,
            null,
            new[] { typeof(DeformableSprite), typeof(Camera), typeof(Vector2), typeof(Color), typeof(bool) },
            null);
        MethodInfo? mBodyDrawSpriteFresh = typeof(ClientDrawCoreOpt).GetMethod(nameof(DrawLimbBodySpriteFresh), AF);
        MethodInfo? mBodyDrawDeformFresh = typeof(ClientDrawCoreOpt).GetMethod(nameof(DrawLimbBodyDeformFresh), AF);

        int bodyUpdateEdits = 0;
        int bodyDrawEdits = 0;
        for (int i = 0; i < list.Count; i++)
        {
            if (mBodyUpdateDrawPos != null && mUpdateLimbPosFast != null && list[i].Calls(mBodyUpdateDrawPos))
            {
                list[i].opcode = OpCodes.Call;
                list[i].operand = mUpdateLimbPosFast;
                bodyUpdateEdits++;
                patches++;
            }
            else if (mBodyDrawSpriteOrig != null && mBodyDrawSpriteFresh != null && list[i].Calls(mBodyDrawSpriteOrig))
            {
                list[i].opcode = OpCodes.Call;
                list[i].operand = mBodyDrawSpriteFresh;
                bodyDrawEdits++;
                patches++;
            }
            else if (mBodyDrawDeformOrig != null && mBodyDrawDeformFresh != null && list[i].Calls(mBodyDrawDeformOrig))
            {
                list[i].opcode = OpCodes.Call;
                list[i].operand = mBodyDrawDeformFresh;
                bodyDrawEdits++;
                patches++;
            }
        }
        LimbDrawBodyFreshApplied = bodyUpdateEdits >= 1 && bodyDrawEdits >= 2;

        limbDrawTranspilerApplied = patches > 0;
        return list;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void UpdateLimbDrawPositionIfNeeded(PhysicsBody body, bool interpolate)
    {
        if (interpolate && inDrawMapCharactersBodyFresh)
        {
            SkippedRedundantBodyUpdates++;
            return;
        }
        body.UpdateDrawPosition(interpolate);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void UpdateBodyDrawPositionIfNotFresh(PhysicsBody body, bool interpolate)
    {
        if (interpolate && (inDrawMapCharactersBodyFresh || ReferenceEquals(body, freshDrawPosBody)))
        {
            SkippedRedundantBodyUpdates++;
            return;
        }
        body.UpdateDrawPosition(interpolate);
    }

    internal static void DrawLimbBodyDeformFresh(
        PhysicsBody body,
        DeformableSprite deformSprite,
        Camera cam,
        Vector2 scale,
        Color color,
        bool invert)
    {
        if (inDrawMapCharactersBodyFresh)
        {
            body.Draw(deformSprite, cam, scale, color, invert);
            return;
        }
        PhysicsBody? prev = freshDrawPosBody;
        freshDrawPosBody = body;
        try
        {
            body.Draw(deformSprite, cam, scale, color, invert);
        }
        finally
        {
            freshDrawPosBody = prev;
        }
    }

    internal static void DrawLimbBodySpriteFresh(
        PhysicsBody body,
        SpriteBatch spriteBatch,
        Sprite sprite,
        Color color,
        float? depth,
        float scale,
        bool mirrorX,
        bool mirrorY,
        Vector2? origin)
    {
        if (inDrawMapCharactersBodyFresh)
        {
            body.Draw(spriteBatch, sprite, color, depth, scale, mirrorX, mirrorY, origin);
            return;
        }
        PhysicsBody? prev = freshDrawPosBody;
        freshDrawPosBody = body;
        try
        {
            body.Draw(spriteBatch, sprite, color, depth, scale, mirrorX, mirrorY, origin);
        }
        finally
        {
            freshDrawPosBody = prev;
        }
    }

    private static IEnumerable<CodeInstruction> Transpile_PhysicsBody_Draw(IEnumerable<CodeInstruction> instructions)
    {
        var list = new List<CodeInstruction>(instructions);
        MethodInfo? mBodyUpdateDrawPos = typeof(PhysicsBody).GetMethod(
            nameof(PhysicsBody.UpdateDrawPosition),
            AF,
            null,
            new[] { typeof(bool) },
            null);
        MethodInfo? mUpdateBodyIfNotFresh = typeof(ClientDrawCoreOpt).GetMethod(nameof(UpdateBodyDrawPositionIfNotFresh), AF);
        if (mBodyUpdateDrawPos == null || mUpdateBodyIfNotFresh == null) { return list; }

        bool edited = false;
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i].Calls(mBodyUpdateDrawPos))
            {
                list[i].opcode = OpCodes.Call;
                list[i].operand = mUpdateBodyIfNotFresh;
                edited = true;
            }
        }
        if (edited)
        {
            physicsBodyDrawTranspiledCount++;
        }
        return list;
    }

    private static IEnumerable<CodeInstruction> Transpile_Limb_DrawWearable(IEnumerable<CodeInstruction> instructions)
    {
        var list = new List<CodeInstruction>(instructions);
        MethodInfo? mGetActiveWear = typeof(Limb).GetProperty(nameof(Limb.ActiveWearingItems), AF)?.GetGetMethod(true);
        MethodInfo? mFindClipper = typeof(ClientDrawCoreOpt).GetMethod(nameof(FindAlphaClipper), AF);
        if (mGetActiveWear == null || mFindClipper == null) { return list; }

        for (int i = 0; i <= list.Count - 12; i++)
        {
            if (list[i].opcode == OpCodes.Ldarg_0 &&
                list[i + 1].Calls(mGetActiveWear) &&
                list[i + 11].opcode == OpCodes.Call &&
                list[i + 11].operand is MethodInfo mi && mi.DeclaringType == typeof(Enumerable) && mi.Name == nameof(Enumerable.FirstOrDefault))
            {
                var rep = new[]
                {
                    new CodeInstruction(OpCodes.Ldarg_0),
                    new CodeInstruction(OpCodes.Call, mFindClipper)
                };
                rep[0].labels.AddRange(list[i].labels);
                list.RemoveRange(i, 12);
                list.InsertRange(i, rep);
                limbDrawWearableTranspilerApplied = true;
                break;
            }
        }

        return list;
    }

    private static IEnumerable<CodeInstruction> Transpile_Limb_CalculateDrawParameters(IEnumerable<CodeInstruction> instructions)
    {
        var list = new List<CodeInstruction>(instructions);
        MethodInfo? mGetActiveWear = typeof(Limb).GetProperty(nameof(Limb.ActiveWearingItems), AF)?.GetGetMethod(true);
        MethodInfo? mCountActive = typeof(ClientDrawCoreOpt).GetMethod(nameof(CountActiveWearingItems), AF);
        if (mGetActiveWear == null || mCountActive == null) { return list; }

        for (int i = 0; i <= list.Count - 2; i++)
        {
            if (list[i].Calls(mGetActiveWear) &&
                list[i + 1].opcode == OpCodes.Call &&
                list[i + 1].operand is MethodInfo mi && mi.DeclaringType == typeof(Enumerable) && mi.Name == nameof(Enumerable.Count))
            {
                list[i].opcode = OpCodes.Call;
                list[i].operand = mCountActive;
                list.RemoveAt(i + 1);
                limbCalcDrawTranspilerApplied = true;
                break;
            }
        }

        return list;
    }

    internal static float GetDoorBrokenMaxCondition(Item item)
    {
        List<Repairable> repairables = item.Repairables;
        int count = repairables.Count;
        if (count == 0) { return item.MaxCondition; }

        float minThreshold = repairables[0].RepairThreshold;
        for (int i = 1; i < count; i++)
        {
            float t = repairables[i].RepairThreshold;
            if (t < minThreshold) { minThreshold = t; }
        }
        return minThreshold / 100.0f * item.MaxCondition;
    }

    private static IEnumerable<CodeInstruction> Transpile_Door_Draw(IEnumerable<CodeInstruction> instructions)
    {
        var list = new List<CodeInstruction>(instructions);
        FieldInfo? fItem = typeof(ItemComponent).GetField("item", AF);
        MethodInfo? mGetRepairables = typeof(Item).GetProperty(nameof(Item.Repairables), AF)?.GetGetMethod(true);
        MethodInfo? mHelper = typeof(ClientDrawCoreOpt).GetMethod(nameof(GetDoorBrokenMaxCondition), AF);
        if (fItem == null || mGetRepairables == null || mHelper == null) { return list; }

        for (int i = 0; i <= list.Count - 28; i++)
        {
            if (list[i].opcode == OpCodes.Ldarg_0 &&
                list[i + 1].opcode == OpCodes.Ldfld && Equals(list[i + 1].operand, fItem) &&
                list[i + 2].Calls(mGetRepairables) &&
                list[i + 3].opcode == OpCodes.Call &&
                list[i + 3].operand is MethodInfo anyMi && anyMi.DeclaringType == typeof(Enumerable) && anyMi.Name == nameof(Enumerable.Any))
            {
                int mulIdx = -1;
                for (int k = i + 20; k < Math.Min(list.Count - 1, i + 32); k++)
                {
                    if (list[k].opcode == OpCodes.Mul &&
                        (list[k + 1].opcode == OpCodes.Stloc_2 || list[k + 1].opcode == OpCodes.Stloc_S || list[k + 1].opcode == OpCodes.Stloc))
                    {
                        mulIdx = k;
                        break;
                    }
                }
                if (mulIdx < 0) { continue; }

                var rep = new[]
                {
                    new CodeInstruction(OpCodes.Ldarg_0),
                    new CodeInstruction(OpCodes.Ldfld, fItem),
                    new CodeInstruction(OpCodes.Call, mHelper)
                };
                rep[0].labels.AddRange(list[i].labels);

                list.RemoveRange(i, mulIdx - i + 1);
                list.InsertRange(i, rep);
                doorDrawTranspilerApplied = true;
                break;
            }
        }

        return list;
    }

    private static void InitClientDrawHelpers()
    {
        FieldInfo? fContained = typeof(ItemContainer).GetField("containedItems", AF);
        MethodInfo? mCount = fContained?.FieldType.GetProperty("Count")?.GetGetMethod();
        if (fContained != null && mCount != null && mCount.ReturnType == typeof(int))
        {
            var dm = new DynamicMethod(
                "BaroTurbo_ItemContainerGetContainedCount",
                typeof(int),
                new[] { typeof(ItemContainer) },
                typeof(ItemContainer),
                skipVisibility: true);
            ILGenerator il = dm.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldfld, fContained);
            il.Emit(OpCodes.Callvirt, mCount);
            il.Emit(OpCodes.Ret);
            itemContainerGetContainedCount = (Func<ItemContainer, int>)dm.CreateDelegate(typeof(Func<ItemContainer, int>));
        }

        Assembly baroAsm = typeof(SpriteDeformation).Assembly;
        customDeformationType = baroAsm.GetType("Barotrauma.SpriteDeformations.CustomDeformation");
        motionSensorType = baroAsm.GetType("Barotrauma.Items.Components.MotionSensor");
        Type? posDefType = baroAsm.GetType("Barotrauma.SpriteDeformations.PositionalDeformation");
        positionalDeformationType = posDefType;
        if (posDefType != null)
        {
            MethodInfo? mUpdPos = typeof(LevelObject).GetMethod("UpdatePositionalDeformation", AF, null, new[] { posDefType, typeof(float) }, null);
            if (mUpdPos != null)
            {
                var dm = new DynamicMethod(
                    "BaroTurbo_LevelObjUpdatePosDef",
                    typeof(void),
                    new[] { typeof(LevelObject), typeof(SpriteDeformation), typeof(float) },
                    typeof(LevelObject),
                    skipVisibility: true);
                ILGenerator il = dm.GetILGenerator();
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Castclass, posDefType);
                il.Emit(OpCodes.Ldarg_2);
                il.Emit(OpCodes.Call, mUpdPos);
                il.Emit(OpCodes.Ret);
                levelObjUpdatePositionalDeformation = (Action<LevelObject, SpriteDeformation, float>)dm.CreateDelegate(typeof(Action<LevelObject, SpriteDeformation, float>));
            }
        }
    }

    private static void ResetWalletCache()
    {
        cachedWalletValid = false;
        cachedWalletAmount = 0;
        cachedWalletLangVer = -1;
        cachedWalletFont = null;
        cachedWalletFontSize = 0;
        cachedWalletStr = LocalizedString.EmptyString;
        cachedWalletSize = Vector2.Zero;
    }

    private static bool Pre_CharacterInfo_DrawForeground(bool __runOriginal, CharacterInfo __instance, SpriteBatch spriteBatch)
    {
        if (!__runOriginal || !canFastCharInfoDrawFg || __instance == null) { return true; }
        Character? ch = __instance.Character;
        if (ch is null || !(GameMain.GameSession?.Campaign is MultiPlayerCampaign)) { return false; }

        const int million = 1000000;
        Rectangle infoArea = HUDLayoutSettings.BottomRightInfoArea;
        int xfraction = (int)(infoArea.Width * 0.2f);
        int yoffset = GUI.IntScale(6);
        int walletAmount = ch.Wallet.Balance;
        int langVer = TextManager.LanguageVersion;
        ScalableFont? font = GUIStyle.Font.Value;
        uint fontSize = font?.Size ?? 0;

        LocalizedString str;
        Vector2 size;
        if (cachedWalletValid &&
            cachedWalletAmount == walletAmount &&
            cachedWalletLangVer == langVer &&
            ReferenceEquals(cachedWalletFont, font) &&
            cachedWalletFontSize == fontSize)
        {
            str = cachedWalletStr;
            size = cachedWalletSize;
        }
        else
        {
            str = walletAmount >= million ? TextManager.Get("crewwallet.balance.toomuchtoshow") : TextManager.FormatCurrency(walletAmount);
            size = GUIStyle.Font.MeasureString(str);
            cachedWalletValid = true;
            cachedWalletAmount = walletAmount;
            cachedWalletLangVer = langVer;
            cachedWalletFont = font;
            cachedWalletFontSize = fontSize;
            cachedWalletStr = str;
            cachedWalletSize = size;
        }

        int barHeight = GUI.IntScale(18);
        Rectangle barRect = new Rectangle(
            (int)(infoArea.X + xfraction / 2.5f),
            infoArea.Bottom - barHeight - yoffset,
            infoArea.Width - xfraction,
            barHeight);
        float textScale = Math.Max(0.1f, Math.Min(barRect.Width / size.X, barRect.Height / size.Y)) - 0.01f;

        GUIStyle.WalletPortraitBG.Draw(spriteBatch, barRect, Color.White);

        int iconSize = GUI.IntScale(28);
        int iconXOffset = iconSize / 2;
        Rectangle iconRect = new Rectangle(barRect.Right - iconXOffset, barRect.Top - iconSize / 4, iconSize, iconSize);
        GUIStyle.CrewWalletIconSmall.Draw(spriteBatch, iconRect, Color.White);
        Vector2 scaledSize = size * textScale;
        GUIStyle.Font.DrawString(
            spriteBatch,
            str,
            new Vector2(barRect.Right - iconXOffset - scaledSize.X - GUI.IntScale(4), barRect.Center.Y - scaledSize.Y / 2f),
            GUIStyle.TextColorNormal,
            0f,
            Vector2.Zero,
            textScale,
            SpriteEffects.None,
            0f);
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void GetBoxedCharInfoTintParams(CharacterInfo ci, out object boxedThresh, out object boxedMult)
    {
        float thresh = CharInfoTintHighlightThreshold(ci);
        float mult = CharInfoTintHighlightMultiplier(ci);
        CharInfoTintBoxCache? cache = charInfoTintBoxCaches?.GetOrCreateValue(ci);
        if (cache == null)
        {
            boxedThresh = thresh;
            boxedMult = mult;
            return;
        }

        if (cache.BoxedThreshold == null || cache.LastThreshold != thresh)
        {
            cache.LastThreshold = thresh;
            cache.BoxedThreshold = thresh;
        }
        if (cache.BoxedMultiplier == null || cache.LastMultiplier != mult)
        {
            cache.LastMultiplier = mult;
            cache.BoxedMultiplier = mult;
        }
        boxedThresh = cache.BoxedThreshold;
        boxedMult = cache.BoxedMultiplier;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ApplyCharInfoTintEffect(
        CharacterInfo ci,
        SpriteBatch spriteBatch,
        in SpriteBatch.EffectWithParams ewp,
        Texture2D baseTexture,
        Texture2D tintMaskTexture)
    {
        Dictionary<string, object> p = ewp.Params;
        GetBoxedCharInfoTintParams(ci, out object boxedThresh, out object boxedMult);
        p["xBaseTexture"] = baseTexture;
        p["xTintMaskTexture"] = tintMaskTexture;
        p["xCutoffTexture"] = GUI.WhiteTexture;
        p["baseToCutoffSizeRatio"] = BoxedOneFloat;
        p["highlightThreshold"] = boxedThresh;
        p["highlightMultiplier"] = boxedMult;
        spriteBatch.SwapEffect(ewp);
    }

    private static bool Pre_CharacterInfo_SetHeadEffect(bool __runOriginal, CharacterInfo __instance, SpriteBatch spriteBatch)
    {
        if (!__runOriginal || !canFastCharInfoTintEffects || __instance == null) { return true; }
        ref SpriteBatch.EffectWithParams ewp = ref CharInfoHeadEffectParams(__instance);
        ewp.Effect ??= GameMain.GameScreen.ThresholdTintEffect;
        ewp.Params ??= new Dictionary<string, object>(6);
        ApplyCharInfoTintEffect(
            __instance,
            spriteBatch,
            in ewp,
            __instance.HeadSprite.Texture,
            CharInfoTintMask(__instance)?.Texture ?? GUI.WhiteTexture);
        return false;
    }

    private static bool Pre_CharacterInfo_SetAttachmentEffect(bool __runOriginal, CharacterInfo __instance, SpriteBatch spriteBatch, WearableSprite attachment)
    {
        if (!__runOriginal || !canFastCharInfoTintEffects || __instance == null || attachment == null) { return true; }
        Dictionary<WearableType, SpriteBatch.EffectWithParams> dict = CharInfoAttachmentEffectParams(__instance);
        if (!dict.TryGetValue(attachment.Type, out SpriteBatch.EffectWithParams ewp))
        {
            ewp = new SpriteBatch.EffectWithParams(GameMain.GameScreen.ThresholdTintEffect, new Dictionary<string, object>(6));
            dict.Add(attachment.Type, ewp);
        }
        ApplyCharInfoTintEffect(
            __instance,
            spriteBatch,
            in ewp,
            attachment.Sprite.Texture,
            GUI.WhiteTexture);
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static float Min3(float a, float b, float c)
    {
        return MathF.Min(MathF.Min(a, b), c);
    }

    private static IEnumerable<CodeInstruction> Transpile_GUI_DrawIndicator(IEnumerable<CodeInstruction> instructions)
    {
        var list = new List<CodeInstruction>(instructions);
        MethodInfo? mMathMin = typeof(MathUtils).GetMethod(nameof(MathUtils.Min), AF, null, new[] { typeof(float[]) }, null);
        MethodInfo? mMin3 = typeof(ClientDrawCoreOpt).GetMethod(nameof(Min3), AF);
        if (mMathMin == null || mMin3 == null) { return list; }

        for (int callIdx = 10; callIdx < list.Count; callIdx++)
        {
            if (!list[callIdx].Calls(mMathMin)) { continue; }
            if (list[callIdx - 1].opcode != OpCodes.Stelem_R4) { continue; }

            int newArrIdx = -1;
            int searchMin = Math.Max(1, callIdx - 60);
            for (int k = callIdx - 2; k >= searchMin; k--)
            {
                if (list[k].opcode == OpCodes.Newarr && Equals(list[k].operand, typeof(float)) &&
                    list[k - 1].opcode == OpCodes.Ldc_I4_3)
                {
                    newArrIdx = k;
                    break;
                }
            }
            if (newArrIdx < 0) { continue; }

            var stelems = new List<int>(3);
            for (int k = newArrIdx + 1; k < callIdx; k++)
            {
                if (list[k].opcode == OpCodes.Stelem_R4)
                {
                    stelems.Add(k);
                }
            }

            if (stelems.Count != 3 || stelems[2] != callIdx - 1) { continue; }
            if (newArrIdx + 2 >= stelems[0] ||
                list[newArrIdx + 1].opcode != OpCodes.Dup ||
                list[newArrIdx + 2].opcode != OpCodes.Ldc_I4_0) { continue; }
            if (stelems[0] + 2 >= stelems[1] ||
                list[stelems[0] + 1].opcode != OpCodes.Dup ||
                list[stelems[0] + 2].opcode != OpCodes.Ldc_I4_1) { continue; }
            if (stelems[1] + 2 >= stelems[2] ||
                list[stelems[1] + 1].opcode != OpCodes.Dup ||
                list[stelems[1] + 2].opcode != OpCodes.Ldc_I4_2) { continue; }

            list[newArrIdx - 1].opcode = OpCodes.Nop; list[newArrIdx - 1].operand = null;
            list[newArrIdx].opcode = OpCodes.Nop; list[newArrIdx].operand = null;
            list[newArrIdx + 1].opcode = OpCodes.Nop; list[newArrIdx + 1].operand = null;
            list[newArrIdx + 2].opcode = OpCodes.Nop; list[newArrIdx + 2].operand = null;
            list[stelems[0]].opcode = OpCodes.Nop; list[stelems[0]].operand = null;
            list[stelems[0] + 1].opcode = OpCodes.Nop; list[stelems[0] + 1].operand = null;
            list[stelems[0] + 2].opcode = OpCodes.Nop; list[stelems[0] + 2].operand = null;
            list[stelems[1]].opcode = OpCodes.Nop; list[stelems[1]].operand = null;
            list[stelems[1] + 1].opcode = OpCodes.Nop; list[stelems[1] + 1].operand = null;
            list[stelems[1] + 2].opcode = OpCodes.Nop; list[stelems[1] + 2].operand = null;
            list[stelems[2]].opcode = OpCodes.Nop; list[stelems[2]].operand = null;

            list[callIdx].opcode = OpCodes.Call;
            list[callIdx].operand = mMin3;
            GuiDrawIndicatorTranspilerApplied = true;
            break;
        }

        return list;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Item? GetFirstContainedItemNoAlloc(Inventory? inv)
    {
        if (inv == null) { return null; }
        Inventory.ItemSlot[] slots = InvSlots(inv);
        int cap = Math.Min(inv.Capacity, slots.Length);
        for (int i = 0; i < cap; i++)
        {
            List<Item> items = ItemSlotItems(slots[i]);
            for (int j = 0; j < items.Count; j++)
            {
                Item? contained = items[j];
                if (contained != null)
                {
                    return contained;
                }
            }
        }
        return null;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Item? GetFirstContainedItemNoAlloc(Item item)
    {
        ItemInventory? ownInv = ItemOwnInventoryField(item);
        if (ownInv == null) { return null; }
        ImmutableArray<ItemInventory> ownInvs = item.OwnInventories;
        if (ownInvs.IsDefault || ownInvs.Length < 2)
        {
            return GetFirstContainedItemNoAlloc(ownInv);
        }
        for (int i = 0; i < ownInvs.Length; i++)
        {
            Item? found = GetFirstContainedItemNoAlloc(ownInvs[i]);
            if (found != null)
            {
                return found;
            }
        }
        return null;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Color GetItemSpriteColorNoAlloc(Item item, Color? defaultColor = null, bool withHighlight = false)
    {
        Color color = defaultColor ?? ItemSpriteColorField(item);
        if (item.Prefab.UseContainedSpriteColor)
        {
            Item? first = GetFirstContainedItemNoAlloc(item);
            if (first != null)
            {
                color = first.ContainerColor;
            }
        }
        if (withHighlight && item.IsHighlighted)
        {
            if (!GUI.DisableItemHighlights && !ReferenceEquals(Screen.Selected, GameMain.GameScreen))
            {
                color = GUIStyle.Orange * Math.Max(GetItemSpriteColorNoAlloc(item).A / 255.0f, 0.1f);
            }
            else if (item.HighlightColor.HasValue)
            {
                color = Color.Lerp(color, item.HighlightColor.Value, (MathF.Sin((float)Timing.TotalTime * 3.0f) + 1.0f) / 2.0f);
            }
        }
        return color;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Color GetItemInventoryIconColorNoAlloc(Item item)
    {
        Color color = item.InventoryIconColor;
        if (item.Prefab.UseContainedInventoryIconColor)
        {
            Item? first = GetFirstContainedItemNoAlloc(item);
            if (first != null)
            {
                color = first.ContainerColor;
            }
        }
        return color;
    }

    private static float GetContainedIndicatorStateNoAlloc(ItemContainer container)
    {
        if (container.ShowConditionInContainedStateIndicator)
        {
            return container.Item.Condition / container.Item.MaxCondition;
        }

        ItemInventory? inv = container.Inventory;
        int targetSlot = Math.Max(container.ContainedStateIndicatorSlot, 0);
        if (inv == null || targetSlot >= inv.Capacity) { return 0.0f; }

        Inventory.ItemSlot[] slots = InvSlots(inv);
        if ((uint)targetSlot >= (uint)slots.Length) { return 0.0f; }

        List<Item> slotItems = ItemSlotItems(slots[targetSlot]);
        Item? containedItem = slotItems.Count > 0 ? slotItems[0] : null;
        int cap = Math.Min(inv.Capacity, slots.Length);

        if (container.ShowTotalStackCapacityInContainedStateIndicator)
        {
            if (containedItem == null)
            {
                for (int s = 0; s < cap && containedItem == null; s++)
                {
                    List<Item> items = ItemSlotItems(slots[s]);
                    for (int k = 0; k < items.Count; k++)
                    {
                        if (container.CanBeContained(items[k], targetSlot))
                        {
                            containedItem = items[k];
                            break;
                        }
                    }
                }
                if (containedItem == null) { return 0.0f; }
            }

            int totalCount = 0;
            for (int s = 0; s < cap; s++)
            {
                totalCount += ItemSlotItems(slots[s]).Count;
            }

            int ignoredItemCount = 0;
            List<RelatedItem>? subContainableItems = container.AllSubContainableItems;
            float targetSlotCapacity = Math.Min(containedItem.Prefab.MaxStackSize, container.GetMaxStackSize(targetSlot));
            float capacity = targetSlotCapacity * container.MainContainerCapacity;
            if (subContainableItems != null && subContainableItems.Count > 0)
            {
                int subCount = subContainableItems.Count;
                bool useMainContainerCapacity = true;
                for (int s = 0; s < cap && useMainContainerCapacity; s++)
                {
                    List<Item> items = ItemSlotItems(slots[s]);
                    for (int k = 0; k < items.Count && useMainContainerCapacity; k++)
                    {
                        Item it = items[k];
                        for (int r = 0; r < subCount; r++)
                        {
                            RelatedItem ri = subContainableItems[r];
                            if (ri.MatchesItem(containedItem))
                            {
                                useMainContainerCapacity = false;
                                break;
                            }
                            if (ri.MatchesItem(it))
                            {
                                ignoredItemCount++;
                            }
                        }
                    }
                }
                if (!useMainContainerCapacity)
                {
                    ignoredItemCount = 0;
                    for (int s = 0; s < cap; s++)
                    {
                        List<Item> items = ItemSlotItems(slots[s]);
                        for (int k = 0; k < items.Count; k++)
                        {
                            Item it = items[k];
                            for (int r = 0; r < subCount; r++)
                            {
                                if (!subContainableItems[r].MatchesItem(it))
                                {
                                    ignoredItemCount++;
                                    break;
                                }
                            }
                        }
                    }
                    capacity = targetSlotCapacity * (container.Capacity - container.MainContainerCapacity);
                }
            }

            int itemCount = totalCount - ignoredItemCount;
            return Math.Min(itemCount / Math.Max(capacity, 1f), 1f);
        }

        if (inv.Capacity == 1 || container.ContainedStateIndicatorSlot > -1)
        {
            if (containedItem == null) { return 0.0f; }
            if (containedItem.GetComponent<ItemContainer>() is { ShowContainedStateIndicator: true } nested)
            {
                return GetContainedIndicatorStateNoAlloc(nested);
            }
            int maxStackSize = Math.Min(containedItem.Prefab.GetMaxStackSize(inv), container.GetMaxStackSize(targetSlot));
            if (maxStackSize == 1)
            {
                return containedItem.Condition / containedItem.MaxCondition;
            }
            return slotItems.Count / (float)maxStackSize;
        }

        return inv.EmptySlotCount / (float)inv.Capacity;
    }

    private static bool Pre_ItemContainer_GetContainedIndicatorState(bool __runOriginal, ItemContainer __instance, ref float __result)
    {
        if (!__runOriginal || !canFastItemContainerIndicator || __instance == null) { return true; }
        __result = GetContainedIndicatorStateNoAlloc(__instance);
        return false;
    }

    private static bool Pre_GUIComponent_GetChildByUserData(bool __runOriginal, GUIComponent __instance, object obj, ref GUIComponent? __result)
    {
        if (!__runOriginal || !canFastGuiChildLookup || __instance?.RectTransform == null) { return true; }
        FastGuiChildLookups++;
        __result = FindChildUserDataCore(__instance, obj, recursive: false);
        return false;
    }

    private static GUIComponent? FindChildPredicateCore(GUIComponent comp, Func<GUIComponent, bool> predicate, bool recursive)
    {
        List<RectTransform> children = RectTransformChildren(comp.RectTransform);
        int count = children.Count;
        for (int i = 0; i < count; i++)
        {
            GUIComponent child = children[i].GUIComponent;
            if (predicate(child)) { return child; }
        }
        if (recursive)
        {
            for (int i = 0; i < count; i++)
            {
                GUIComponent? found = FindChildPredicateCore(children[i].GUIComponent, predicate, true);
                if (found != null) { return found; }
            }
        }
        return null;
    }

    private static bool Pre_GUIComponent_FindChildPredicate(
        bool __runOriginal,
        GUIComponent __instance,
        Func<GUIComponent, bool>? predicate,
        bool recursive,
        ref GUIComponent? __result)
    {
        if (!__runOriginal || !canFastGuiChildLookup || predicate == null || __instance?.RectTransform == null) { return true; }
        FastGuiChildLookups++;
        __result = FindChildPredicateCore(__instance, predicate, recursive);
        return false;
    }

    private static GUIComponent? FindChildUserDataCore(GUIComponent comp, object? userData, bool recursive)
    {
        List<RectTransform> children = RectTransformChildren(comp.RectTransform);
        int count = children.Count;
        for (int i = 0; i < count; i++)
        {
            GUIComponent child = children[i].GUIComponent;
            if (Equals(child.UserData, userData)) { return child; }
        }
        if (recursive)
        {
            for (int i = 0; i < count; i++)
            {
                GUIComponent? found = FindChildUserDataCore(children[i].GUIComponent, userData, true);
                if (found != null) { return found; }
            }
        }
        return null;
    }

    private static bool Pre_GUIComponent_FindChildUserData(
        bool __runOriginal,
        GUIComponent __instance,
        object? userData,
        bool recursive,
        ref GUIComponent? __result)
    {
        if (!__runOriginal || !canFastGuiChildLookup || __instance?.RectTransform == null) { return true; }
        FastGuiChildLookups++;
        __result = FindChildUserDataCore(__instance, userData, recursive);
        return false;
    }

    internal static Vector2[,]? ComputeDeformationInto(
        List<SpriteDeformation> animations,
        Vector2 scale,
        bool flippedHorizontally,
        bool inverseY,
        Vector2[,]? existingBuffer,
        out bool reused)
    {
        reused = false;
        int animCount = animations.Count;
        for (int i = 0; i < animCount; i++)
        {
            SpriteDeformation anim = animations[i];
            Point pRes = anim.Params.Resolution;
            Vector2[,] arr = SpriteDefGetDeformationArr(anim);
            if (arr == null || pRes.X != arr.GetLength(0) || pRes.Y != arr.GetLength(1))
            {
                SpriteDefSetDeformationArr(anim, new Vector2[pRes.X, pRes.Y]);
            }
        }

        Point resolution = animations[0].Resolution;
        for (int i = 1; i < animCount; i++)
        {
            if (animations[i].Resolution != resolution)
            {
                return null;
            }
        }

        int resX = resolution.X;
        int resY = resolution.Y;
        Vector2[,] deformation;
        if (existingBuffer != null && existingBuffer.GetLength(0) == resX && existingBuffer.GetLength(1) == resY)
        {
            deformation = existingBuffer;
            reused = true;
            ReusedDeformBuffers++;
            if (animations[0].Params.BlendMode != SpriteDeformation.DeformationBlendMode.Override)
            {
                Array.Clear(deformation, 0, deformation.Length);
            }
        }
        else
        {
            deformation = new Vector2[resX, resY];
        }

        Type? customDefType = customDeformationType;
        for (int i = 0; i < animCount; i++)
        {
            SpriteDeformation anim = animations[i];
            bool flipY = inverseY && customDefType != null && customDefType.IsInstanceOfType(anim);
            SpriteDefGetDeformation(anim, out Vector2[,] animDef, out float multiplier, flippedHorizontally, inverseY);
            SpriteDeformation.DeformationBlendMode mode = anim.Params.BlendMode;
            Vector2 scaleMult = scale * multiplier;

            if (mode == SpriteDeformation.DeformationBlendMode.Override)
            {
                for (int x = 0; x < resX; x++)
                {
                    for (int y = 0; y < resY; y++)
                    {
                        int dstY = flipY ? (resY - 1 - y) : y;
                        deformation[x, dstY] = animDef[x, y] * scaleMult;
                    }
                }
            }
            else if (mode == SpriteDeformation.DeformationBlendMode.Add)
            {
                for (int x = 0; x < resX; x++)
                {
                    for (int y = 0; y < resY; y++)
                    {
                        int dstY = flipY ? (resY - 1 - y) : y;
                        deformation[x, dstY] += animDef[x, y] * scaleMult;
                    }
                }
            }
            else if (mode == SpriteDeformation.DeformationBlendMode.Multiply)
            {
                for (int x = 0; x < resX; x++)
                {
                    for (int y = 0; y < resY; y++)
                    {
                        int dstY = flipY ? (resY - 1 - y) : y;
                        deformation[x, dstY] *= animDef[x, y] * multiplier;
                    }
                }
            }
        }

        return deformation;
    }

    internal static Vector2[,] GetCachedLimbDeformation(
        IEnumerable<SpriteDeformation> animations,
        Vector2 size,
        bool flippedHorizontally,
        bool inverseY,
        Limb limb)
    {
        if (!canFastSpriteDeformation || animations is not List<SpriteDeformation> list || list.Count == 0)
        {
            return SpriteDeformation.GetDeformation(animations, size, flippedHorizontally, inverseY);
        }

        CachedLimbDeform? entry = limbDeformCaches?.GetOrCreateValue(limb);
        if (entry == null)
        {
            Vector2[,]? uncached = ComputeDeformationInto(list, size, flippedHorizontally, inverseY, existingBuffer: null, out _);
            return uncached ?? SpriteDeformation.GetDeformation(animations, size, flippedHorizontally, inverseY);
        }

        ref LimbDeformSlot slot = ref (inverseY ? ref entry.InvertedY : ref entry.Normal);
        double totalTime = Timing.TotalTime;
        bool canTimeCache = Screen.Selected is not { IsEditor: true };
        if (canTimeCache &&
            slot.Valid &&
            slot.Buffer != null &&
            slot.TotalTime == totalTime &&
            slot.FlippedHorizontally == flippedHorizontally &&
            slot.Size == size &&
            slot.ActiveCount == list.Count &&
            ReferenceEquals(slot.ActiveListRef, list))
        {
            CachedLimbDeformHits++;
            return slot.Buffer;
        }

        Vector2[,]? res = ComputeDeformationInto(list, size, flippedHorizontally, inverseY, slot.Buffer, out _);
        if (res == null)
        {
            slot.Valid = false;
            return SpriteDeformation.GetDeformation(animations, size, flippedHorizontally, inverseY);
        }

        slot.Buffer = res;
        slot.TotalTime = totalTime;
        slot.Size = size;
        slot.ActiveListRef = list;
        slot.ActiveCount = list.Count;
        slot.FlippedHorizontally = flippedHorizontally;
        slot.Valid = canTimeCache;
        return res;
    }

    private static bool Pre_SpriteDeformation_GetDeformation(
        bool __runOriginal,
        IEnumerable<SpriteDeformation> animations,
        Vector2 scale,
        bool flippedHorizontally,
        bool inverseY,
        ref Vector2[,] __result)
    {
        if (!__runOriginal || !canFastSpriteDeformation || animations is not List<SpriteDeformation> list || list.Count == 0)
        {
            return true;
        }
        Vector2[,]? res = ComputeDeformationInto(list, scale, flippedHorizontally, inverseY, existingBuffer: null, out _);
        if (res == null) { return true; }
        __result = res;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector2[,] UpdateDeformationBuffer<TOwner>(
        TOwner owner,
        List<SpriteDeformation> list,
        Vector2 scale,
        bool flippedHorizontally,
        Vector2[,]? existingBuffer,
        Action<TOwner, Vector2[,]> setter)
    {
        Vector2[,]? buf = ComputeDeformationInto(list, scale, flippedHorizontally, inverseY: false, existingBuffer, out bool reused);
        if (buf == null)
        {
            buf = SpriteDeformation.GetDeformation(list, scale, flippedHorizontally: flippedHorizontally);
            reused = false;
        }
        if (!reused)
        {
            setter(owner, buf);
        }
        return buf;
    }

    private static bool Pre_LevelObject_UpdateDeformations(bool __runOriginal, LevelObject __instance, float deltaTime)
    {
        if (!__runOriginal || !canFastSpriteDeformation || __instance == null) { return true; }
        DeformableSprite? ds = __instance.ActivePrefab?.DeformableSprite;
        if (ds == null) { return false; }

        List<SpriteDeformation> list = LevelObjSpriteDeformations(__instance);
        int count = list.Count;
        if (count == 0) { return true; }

        Type? posDefType = positionalDeformationType;
        Action<LevelObject, SpriteDeformation, float>? updPosDef = levelObjUpdatePositionalDeformation;
        if (posDefType != null && updPosDef == null) { return true; }

        for (int i = 0; i < count; i++)
        {
            SpriteDeformation def = list[i];
            if (posDefType != null && posDefType.IsInstanceOfType(def))
            {
                updPosDef!(__instance, def, deltaTime);
            }
            def.Update(deltaTime);
        }

        Vector2[,] buf = UpdateDeformationBuffer(
            __instance,
            list,
            ds.Size,
            flippedHorizontally: false,
            __instance.CurrentSpriteDeformation,
            static (o, v) => LevelObjSetCurrentDeformation(o, v));

        LightSource[]? lights = __instance.LightSources;
        if (lights != null)
        {
            for (int i = 0; i < lights.Length; i++)
            {
                lights[i]?.DeformableLightSprite?.Deform(buf);
            }
        }
        return false;
    }

    private static bool Pre_BackgroundCreature_UpdateDeformations(bool __runOriginal, BackgroundCreature __instance, float deltaTime, bool flippedHorizontally)
    {
        if (!__runOriginal || !canFastSpriteDeformation || __instance == null) { return true; }

        List<SpriteDeformation> unique = BgCreatureUniqueDeformations(__instance);
        for (int i = 0; i < unique.Count; i++)
        {
            unique[i].Update(deltaTime);
        }

        List<SpriteDeformation> spriteDefs = BgCreatureSpriteDeformations(__instance);
        if (spriteDefs.Count > 0)
        {
            UpdateDeformationBuffer(
                __instance,
                spriteDefs,
                __instance.Prefab.DeformableSprite.Size,
                flippedHorizontally,
                __instance.CurrentSpriteDeformation,
                static (o, v) => BgCreatureSetCurrentDeformation(o, v));
        }

        List<SpriteDeformation> lightDefs = BgCreatureLightDeformations(__instance);
        if (lightDefs.Count > 0)
        {
            UpdateDeformationBuffer(
                __instance,
                lightDefs,
                __instance.Prefab.DeformableLightSprite.Size,
                flippedHorizontally,
                __instance.CurrentLightSpriteDeformation,
                static (o, v) => BgCreatureSetCurrentLightDeformation(o, v));
        }
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool HasContainedItemsToDraw(ItemContainer container)
    {
        Func<ItemContainer, int>? getCount = itemContainerGetContainedCount;
        return getCount == null || getCount(container) > 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int FindInventorySlotIndexDirect(Inventory inv, Item item)
    {
        Inventory.ItemSlot[] slots = InvSlots(inv);
        int cap = Math.Min(inv.Capacity, slots.Length);
        for (int i = 0; i < cap; i++)
        {
            List<Item> items = ItemSlotItems(slots[i]);
            for (int k = 0; k < items.Count; k++)
            {
                if (ReferenceEquals(items[k], item)) { return i; }
            }
        }
        return -1;
    }

    internal static void DrawNestedItemContainersNoAlloc(Item item, SpriteBatch spriteBatch, float depth, Color? overrideColor)
    {
        List<ItemComponent> comps = item.Components;
        for (int i = 0; i < comps.Count; i++)
        {
            if (comps[i] is ItemContainer ic && !ItemContainerHideItems(ic))
            {
                ic.DrawContainedItems(spriteBatch, depth, overrideColor);
            }
        }
    }

    private static IEnumerable<CodeInstruction> Transpile_ItemContainer_DrawContainedItems(IEnumerable<CodeInstruction> instructions, ILGenerator il)
    {
        var list = new List<CodeInstruction>(instructions);
        MethodInfo? mHasItems = typeof(ClientDrawCoreOpt).GetMethod(nameof(HasContainedItemsToDraw), AF);
        MethodInfo? mFindIndex = typeof(Inventory).GetMethod(nameof(Inventory.FindIndex), AF, null, new[] { typeof(Item) }, null);
        MethodInfo? mFindIndexFast = typeof(ClientDrawCoreOpt).GetMethod(nameof(FindInventorySlotIndexDirect), AF);
        MethodInfo? mDrawNested = typeof(ClientDrawCoreOpt).GetMethod(nameof(DrawNestedItemContainersNoAlloc), AF);
        MethodInfo? mDrawContained = typeof(ItemContainer).GetMethod(nameof(ItemContainer.DrawContainedItems), AF, null, new[] { typeof(SpriteBatch), typeof(float), typeof(Color?) }, null);
        if (mHasItems == null || mDrawNested == null || mDrawContained == null || list.Count == 0) { return list; }

        int edits = 0;

        if (mFindIndex != null && mFindIndexFast != null)
        {
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i].Calls(mFindIndex))
                {
                    list[i].opcode = OpCodes.Call;
                    list[i].operand = mFindIndexFast;
                    edits++;
                }
            }
        }

        for (int i = 0; i < list.Count; i++)
        {
            if ((list[i].opcode == OpCodes.Callvirt || list[i].opcode == OpCodes.Call) &&
                list[i].operand is MethodInfo mi &&
                mi.DeclaringType == typeof(Item) &&
                mi.Name == nameof(Item.GetComponents) &&
                mi.IsGenericMethod &&
                mi.GetGenericArguments().Length == 1 &&
                mi.GetGenericArguments()[0] == typeof(ItemContainer))
            {
                int endFinallyIdx = -1;
                CodeInstruction? ldDepth = null;
                for (int k = i + 1; k < Math.Min(list.Count, i + 45); k++)
                {
                    if (ldDepth == null && list[k].Calls(mDrawContained) && k >= 2)
                    {
                        ldDepth = new CodeInstruction(list[k - 2].opcode, list[k - 2].operand);
                    }
                    if (list[k].opcode == OpCodes.Endfinally)
                    {
                        endFinallyIdx = k;
                        break;
                    }
                }
                if (endFinallyIdx > i && ldDepth != null)
                {
                    var rep = new[]
                    {
                        new CodeInstruction(OpCodes.Ldarg_1),
                        ldDepth,
                        new CodeInstruction(OpCodes.Ldarg_3),
                        new CodeInstruction(OpCodes.Call, mDrawNested)
                    };
                    rep[0].labels.AddRange(list[i].labels);
                    list.RemoveRange(i, endFinallyIdx - i + 1);
                    list.InsertRange(i, rep);
                    edits++;
                    break;
                }
            }
        }

        Label continueLabel = il.DefineLabel();
        var guard = new[]
        {
            new CodeInstruction(OpCodes.Ldarg_0),
            new CodeInstruction(OpCodes.Call, mHasItems),
            new CodeInstruction(OpCodes.Brtrue, continueLabel),
            new CodeInstruction(OpCodes.Ret)
        };
        guard[0].labels.AddRange(list[0].labels);
        list[0].labels.Clear();
        list[0].labels.Add(continueLabel);
        list.InsertRange(0, guard);
        edits++;

        ItemContainerDrawTranspilerApplied = edits >= 2;
        return list;
    }

    internal static bool HasActiveWearableNoAlloc(Item item)
    {
        List<ItemComponent> comps = item.Components;
        for (int i = 0; i < comps.Count; i++)
        {
            if (comps[i] is Wearable w && w.IsActive)
            {
                return true;
            }
        }
        return false;
    }

    internal static void DrawDrawableComponentFast(IDrawableComponent comp, SpriteBatch spriteBatch, bool editing, float depth, Color? overrideColor)
    {
        if (!editing && !GameMain.DebugDraw && !ConnectionPanel.ShouldDebugDrawWiring)
        {
            if (comp is Repairable && canSkipRepairableDraw)
            {
                SkippedDrawableComponents++;
                return;
            }
            if (comp is ItemContainer ic && canSkipItemContainerDraw)
            {
                if (ItemContainerHideItems(ic) || (itemContainerGetContainedCount != null && itemContainerGetContainedCount(ic) == 0))
                {
                    SkippedDrawableComponents++;
                    return;
                }
            }
            if (canSkipMotionSensorDraw && motionSensorType != null && comp.GetType() == motionSensorType)
            {
                SkippedDrawableComponents++;
                return;
            }
            if (comp is WifiComponent && canSkipWifiDraw)
            {
                SkippedDrawableComponents++;
                return;
            }
            if (comp is TriggerComponent && canSkipTriggerDraw)
            {
                SkippedDrawableComponents++;
                return;
            }
        }
        comp.Draw(spriteBatch, editing, depth, overrideColor);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsItemLayerVisibleFast(MapEntity entity)
    {
        if (Screen.Selected is not SubEditorScreen) { return true; }
        return SubEditorScreen.IsLayerVisible(entity);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void DrawItemDecorativeSpritesIfAny(
        Item item,
        SpriteBatch spriteBatch,
        Vector2 drawPos,
        bool flipX,
        bool flipY,
        float rotation,
        float depth,
        Color? overrideColor,
        float? highlightBlurDistance)
    {
        if (!canFastItemDrawDecorative)
        {
            item.DrawDecorativeSprites(spriteBatch, drawPos, flipX, flipY, rotation, depth, overrideColor, highlightBlurDistance);
            return;
        }
        DrawItemDecorativeSpritesCore(item, spriteBatch, drawPos, flipX, flipY, rotation, depth, overrideColor, highlightBlurDistance);
    }

    private static IEnumerable<CodeInstruction> Transpile_Item_Draw(IEnumerable<CodeInstruction> instructions)
    {
        var list = new List<CodeInstruction>(instructions);
        MethodInfo? mHasWearable = typeof(ClientDrawCoreOpt).GetMethod(nameof(HasActiveWearableNoAlloc), AF);
        MethodInfo? mDrawCompOrig = typeof(IDrawableComponent).GetMethod(
            nameof(IDrawableComponent.Draw),
            AF,
            null,
            new[] { typeof(SpriteBatch), typeof(bool), typeof(float), typeof(Color?) },
            null);
        MethodInfo? mDrawCompFast = typeof(ClientDrawCoreOpt).GetMethod(nameof(DrawDrawableComponentFast), AF);
        MethodInfo? mIsLayerVisibleOrig = typeof(SubEditorScreen).GetMethod(
            nameof(SubEditorScreen.IsLayerVisible),
            AF,
            null,
            new[] { typeof(MapEntity) },
            null);
        MethodInfo? mIsLayerVisibleFast = typeof(ClientDrawCoreOpt).GetMethod(nameof(IsItemLayerVisibleFast), AF);
        MethodInfo? mDrawDecoOrig = typeof(Item).GetMethod(
            nameof(Item.DrawDecorativeSprites),
            AF,
            null,
            new[] { typeof(SpriteBatch), typeof(Vector2), typeof(bool), typeof(bool), typeof(float), typeof(float), typeof(Color?), typeof(float?) },
            null);
        MethodInfo? mDrawDecoFast = typeof(ClientDrawCoreOpt).GetMethod(nameof(DrawItemDecorativeSpritesIfAny), AF);
        if (mHasWearable == null || mDrawCompOrig == null || mDrawCompFast == null) { return list; }

        int edits = 0;

        for (int i = 0; i < list.Count - 4; i++)
        {
            if ((list[i].opcode == OpCodes.Call || list[i].opcode == OpCodes.Callvirt) &&
                list[i].operand is MethodInfo mi &&
                mi.DeclaringType == typeof(Item) &&
                mi.Name == nameof(Item.GetComponents) &&
                mi.IsGenericMethod &&
                mi.GetGenericArguments().Length == 1 &&
                mi.GetGenericArguments()[0] == typeof(Wearable))
            {
                int anyIdx = -1;
                for (int k = i + 1; k < Math.Min(list.Count, i + 14); k++)
                {
                    if (list[k].opcode == OpCodes.Call &&
                        list[k].operand is MethodInfo anyMi &&
                        anyMi.DeclaringType == typeof(Enumerable) &&
                        anyMi.Name == nameof(Enumerable.Any))
                    {
                        anyIdx = k;
                        break;
                    }
                }
                if (anyIdx > i)
                {
                    var callInst = new CodeInstruction(OpCodes.Call, mHasWearable);
                    callInst.labels.AddRange(list[i].labels);
                    list.RemoveRange(i, anyIdx - i + 1);
                    list.Insert(i, callInst);
                    edits++;
                    break;
                }
            }
        }

        int layerEdits = 0;
        int decoEdits = 0;
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i].Calls(mDrawCompOrig))
            {
                list[i].opcode = OpCodes.Call;
                list[i].operand = mDrawCompFast;
                edits++;
            }
            else if (mIsLayerVisibleOrig != null && mIsLayerVisibleFast != null && list[i].Calls(mIsLayerVisibleOrig))
            {
                list[i].opcode = OpCodes.Call;
                list[i].operand = mIsLayerVisibleFast;
                layerEdits++;
                edits++;
            }
            else if (mDrawDecoOrig != null && mDrawDecoFast != null && list[i].Calls(mDrawDecoOrig))
            {
                list[i].opcode = OpCodes.Call;
                list[i].operand = mDrawDecoFast;
                decoEdits++;
                edits++;
            }
        }

        ItemDrawLayerFastApplied = layerEdits >= 1;
        ItemDrawDecoSkipApplied = decoEdits >= 3;
        ItemDrawTranspilerApplied = edits >= 2;
        return list;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void DrawItemDecorativeSpritesCore(
        Item item,
        SpriteBatch spriteBatch,
        Vector2 drawPos,
        bool flipX,
        bool flipY,
        float rotation,
        float depth,
        Color? overrideColor,
        float? highlightBlurDistance)
    {
        ImmutableArray<DecorativeSprite> decorativeSprites = item.Prefab.DecorativeSprites;
        if (decorativeSprites.IsDefaultOrEmpty)
        {
            if (highlightBlurDistance.HasValue)
            {
                GameMain.LightManager.SolidColorEffect.Parameters["blurDistance"].SetValue(highlightBlurDistance.Value);
            }
            return;
        }
        DrawItemDecorativeSpritesLoop(item, decorativeSprites, spriteBatch, drawPos, flipX, flipY, rotation, depth, overrideColor, highlightBlurDistance);
    }

    private static void DrawItemDecorativeSpritesLoop(
        Item item,
        ImmutableArray<DecorativeSprite> decorativeSprites,
        SpriteBatch spriteBatch,
        Vector2 drawPos,
        bool flipX,
        bool flipY,
        float rotation,
        float depth,
        Color? overrideColor,
        float? highlightBlurDistance)
    {
        Dictionary<DecorativeSprite, DecorativeSprite.State> animStates = ItemSpriteAnimState(item);
        Sprite? activeSp = ItemActiveSpriteField(item);
        float activeDepth = activeSp?.Depth ?? 0f;
        float itemScale = item.Scale;
        bool resize = item.ResizeHorizontal || item.ResizeVertical;
        Color baseColor = default;
        bool baseColorComputed = false;

        for (int i = 0; i < decorativeSprites.Length; i++)
        {
            DecorativeSprite decorativeSprite = decorativeSprites[i];
            DecorativeSprite.State state = animStates[decorativeSprite];
            if (!state.IsActive) { continue; }

            Color decorativeSpriteColor;
            if (overrideColor.HasValue)
            {
                decorativeSpriteColor = overrideColor.Value;
            }
            else
            {
                if (!baseColorComputed)
                {
                    baseColor = GetItemSpriteColorNoAlloc(item, ItemSpriteColorField(item));
                    baseColorComputed = true;
                }
                decorativeSpriteColor = GetItemSpriteColorNoAlloc(item, decorativeSprite.Color).Multiply(baseColor);
            }

            if (highlightBlurDistance.HasValue)
            {
                GameMain.LightManager.SetHighlightBlurDistance(decorativeSprite.Sprite, highlightBlurDistance.Value);
            }

            Vector2 offset = decorativeSprite.GetOffset(
                ref state.OffsetState,
                state.RandomOffsetMultiplier,
                flipX ^ flipY ? -rotation : rotation) * itemScale;

            if (resize)
            {
                Rectangle r = item.Rect;
                Vector2 itemDrawPos = item.DrawPosition;
                decorativeSprite.Sprite.DrawTiled(
                    spriteBatch,
                    new Vector2(itemDrawPos.X + offset.X - r.Width / 2, -(itemDrawPos.Y + offset.Y + r.Height / 2)),
                    new Vector2(r.Width, r.Height),
                    color: decorativeSpriteColor,
                    textureScale: Vector2.One * itemScale,
                    depth: Math.Min(depth + (decorativeSprite.Sprite.Depth - activeDepth), 0.999f));
            }
            else
            {
                float spriteRotation = decorativeSprite.GetRotation(ref state.RotationState, state.RandomRotationFactor);
                Vector2 origin = decorativeSprite.Sprite.Origin;
                SpriteEffects spriteEffects = SpriteEffects.None;
                if (flipX && item.Prefab.CanSpriteFlipX)
                {
                    offset.X = -offset.X;
                    origin.X = -origin.X + decorativeSprite.Sprite.size.X;
                    spriteEffects = SpriteEffects.FlipHorizontally;
                }
                if (flipY && item.Prefab.CanSpriteFlipY)
                {
                    offset.Y = -offset.Y;
                    origin.Y = -origin.Y + decorativeSprite.Sprite.size.Y;
                    spriteEffects |= SpriteEffects.FlipVertically;
                }
                decorativeSprite.Sprite.Draw(
                    spriteBatch,
                    new Vector2(drawPos.X + offset.X, -(drawPos.Y + offset.Y)),
                    decorativeSpriteColor,
                    origin,
                    -rotation + spriteRotation,
                    decorativeSprite.GetScale(ref state.ScaleState, state.RandomScaleFactor) * itemScale,
                    spriteEffects ^ decorativeSprite.SpriteEffects,
                    depth: depth + (decorativeSprite.Sprite.Depth - activeDepth));
            }
        }

        if (highlightBlurDistance.HasValue)
        {
            GameMain.LightManager.SolidColorEffect.Parameters["blurDistance"].SetValue(highlightBlurDistance.Value);
        }
    }

    private static bool Pre_Item_DrawDecorativeSprites(
        bool __runOriginal,
        Item __instance,
        SpriteBatch spriteBatch,
        Vector2 drawPos,
        bool flipX,
        bool flipY,
        float rotation,
        float depth,
        Color? overrideColor,
        float? highlightBlurDistance)
    {
        if (!__runOriginal || !canFastItemDrawDecorative || __instance == null) { return true; }
        DrawItemDecorativeSpritesCore(__instance, spriteBatch, drawPos, flipX, flipY, rotation, depth, overrideColor, highlightBlurDistance);
        return false;
    }

    private static bool Pre_LightComponent_GetLightOffset(bool __runOriginal, LightComponent __instance, ref Vector2 __result)
    {
        if (!__runOriginal || !canFastLightOffset || __instance == null) { return true; }
        Vector2 lo = __instance.LightOffset;
        if (lo == Vector2.Zero)
        {
            __result = Vector2.Zero;
            return false;
        }
        Item it = __instance.Item;
        Vector2 flipped = lo * it.Scale;
        if (it.FlippedX) { flipped.X = -flipped.X; }
        if (it.FlippedY) { flipped.Y = -flipped.Y; }
        float rot = it.RotationRad;
        if (rot == 0f)
        {
            __result = flipped;
            return false;
        }
        float c = MathF.Cos(-rot);
        float s = MathF.Sin(-rot);
        __result = new Vector2(flipped.X * c - flipped.Y * s, flipped.X * s + flipped.Y * c);
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsMapEntitySelectedFast(MapEntity entity)
    {
        HashSet<MapEntity> selected = MapEntity.SelectedList;
        return selected.Count > 0 && selected.Contains(entity);
    }

    private static List<CodeInstruction> ReplaceIsSelectedCalls(IEnumerable<CodeInstruction> instructions, out bool applied)
    {
        var list = new List<CodeInstruction>(instructions);
        applied = false;
        MethodInfo? mGetIsSelected = typeof(MapEntity).GetProperty(nameof(MapEntity.IsSelected), AF)?.GetGetMethod(true);
        MethodInfo? mIsSelectedFast = typeof(ClientDrawCoreOpt).GetMethod(nameof(IsMapEntitySelectedFast), AF);
        if (mGetIsSelected == null || mIsSelectedFast == null) { return list; }

        for (int i = 0; i < list.Count; i++)
        {
            if (list[i].Calls(mGetIsSelected))
            {
                list[i].opcode = OpCodes.Call;
                list[i].operand = mIsSelectedFast;
                applied = true;
            }
        }

        return list;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Vector2 RotatedUnitXRadiansFast(float radians)
    {
        if (radians == 0f) { return Vector2.UnitX; }
        (float s, float c) = MathF.SinCos(radians);
        return new Vector2(c, s);
    }

    private static bool IsLdarg4(CodeInstruction ci)
    {
        if (ci.opcode != OpCodes.Ldarg_S && ci.opcode != OpCodes.Ldarg) { return false; }
        if (ci.operand is byte b) { return b == 4; }
        if (ci.operand is short s) { return s == 4; }
        if (ci.operand is int idx) { return idx == 4; }
        if (ci.operand is ParameterInfo pi) { return pi.Position == 3; }
        return false;
    }

    private static IEnumerable<CodeInstruction> Transpile_Structure_Draw(IEnumerable<CodeInstruction> instructions)
    {
        List<CodeInstruction> list = ReplaceIsSelectedCalls(instructions, out bool applied);

        MethodInfo? mRotUnitXOrig = typeof(MathUtils).GetMethod(
            nameof(MathUtils.RotatedUnitXRadians),
            AF,
            null,
            new[] { typeof(float) },
            null);
        MethodInfo? mRotUnitXFast = typeof(ClientDrawCoreOpt).GetMethod(nameof(RotatedUnitXRadiansFast), AF);
        if (mRotUnitXOrig != null && mRotUnitXFast != null)
        {
            int trigEdits = 0;
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i].Calls(mRotUnitXOrig))
                {
                    list[i].opcode = OpCodes.Call;
                    list[i].operand = mRotUnitXFast;
                    trigEdits++;
                }
            }
            if (trigEdits > 0)
            {
                StructureDrawTrigFastApplied = true;
                applied = true;
            }
        }

        MethodInfo? mGetTech = typeof(Effect).GetProperty(nameof(Effect.CurrentTechnique), AF)?.GetGetMethod(true);
        MethodInfo? mGetPasses = typeof(EffectTechnique).GetProperty(nameof(EffectTechnique.Passes), AF)?.GetGetMethod(true);
        MethodInfo? mGetPassItem = typeof(EffectPassCollection).GetMethod("get_Item", AF, null, new[] { typeof(int) }, null);
        MethodInfo? mPassApply = typeof(EffectPass).GetMethod(nameof(EffectPass.Apply), AF, null, Type.EmptyTypes, null);
        FieldInfo? fDmgCutoff = typeof(Submarine).GetField(nameof(Submarine.DamageEffectCutoff), AF);
        if (mGetTech != null && mGetPasses != null && mGetPassItem != null && mPassApply != null && fDmgCutoff != null)
        {
            for (int i = 0; i <= list.Count - 8; i++)
            {
                if (IsLdarg4(list[i]) &&
                    list[i + 1].Calls(mGetTech) &&
                    list[i + 2].Calls(mGetPasses) &&
                    list[i + 3].opcode == OpCodes.Ldc_I4_0 &&
                    list[i + 4].Calls(mGetPassItem) &&
                    list[i + 5].Calls(mPassApply) &&
                    ((list[i + 7].opcode == OpCodes.Stsfld && Equals(list[i + 7].operand, fDmgCutoff)) ||
                     (i + 8 < list.Count && list[i + 8].opcode == OpCodes.Stsfld && Equals(list[i + 8].operand, fDmgCutoff))))
                {
                    bool innerClean = true;
                    for (int k = 1; k <= 5; k++)
                    {
                        if (list[i + k].labels.Count > 0 || list[i + k].blocks.Count > 0)
                        {
                            innerClean = false;
                            break;
                        }
                    }
                    if (!innerClean) { continue; }
                    list[i + 6].labels.AddRange(list[i].labels);
                    if (list[i].blocks.Count > 0)
                    {
                        list[i + 6].blocks.InsertRange(0, list[i].blocks);
                    }
                    list.RemoveRange(i, 6);
                    StructureDrawApplyRemoved = true;
                    applied = true;
                    break;
                }
            }
        }

        StructureDrawTranspilerApplied = applied;
        return list;
    }

    private static IEnumerable<CodeInstruction> Transpile_Wire_Draw(IEnumerable<CodeInstruction> instructions)
    {
        List<CodeInstruction> list = ReplaceIsSelectedCalls(instructions, out bool applied);
        WireDrawTranspilerApplied = applied;
        return list;
    }
#endif
}
