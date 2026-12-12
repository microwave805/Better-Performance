using System;
using System.Buffers;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Barotrauma;
using Barotrauma.Items.Components;
using Barotrauma.Networking;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace BaroTurbo;

internal sealed class NetworkingOpt : ITurboModule
{
    private const BindingFlags AF = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "buf")]
    private static extern ref byte[] WomBuf(WriteOnlyMessage msg);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "seekPos")]
    private static extern ref int WomSeekPos(WriteOnlyMessage msg);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "lengthBits")]
    private static extern ref int WomLengthBits(WriteOnlyMessage msg);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "Buffer")]
    private static extern ref List<byte>? WbfBuffer(WriteOnlyBitField bf);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "index")]
    private static extern ref int WbfIndex(WriteOnlyBitField bf);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "disposed")]
    private static extern ref bool WbfDisposed(WriteOnlyBitField bf);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "index")]
    private static extern ref int RbfIndex(ReadOnlyBitField bf);

#if CLIENT
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "permissions")]
    private static extern ref ClientPermissions ClientPermissionsField(GameClient client);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "debugEntityList")]
    private static extern ref List<IServerSerializable> ClientDebugEntityList(GameClient client);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "lastSentChatMsgID")]
    private static extern ref ushort ClientLastSentChatMsgId(GameClient client);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_EndRoundTimeRemaining")]
    private static extern void ClientSetEndRoundTimeRemaining(GameClient client, float value);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "ReadClientList")]
    private static extern void ClientReadClientList(GameClient client, IReadMessage inc);

    private static ConcurrentDictionary<Identifier, PrefabSelector<AfflictionPrefab>>? afflictionPrefabsRawDict;

    private delegate void ReadEntityPositionHeaderDelegate(IReadMessage inc, out bool isItem, out uint prefabUintId, out ushort entityId);
#endif

    private delegate void StoreCachedVarDelegate(Type structType, object cachedVar);
    private delegate void InitReadOnlyMsgDelegate(object instance, byte[] buffer, int lengthBits, NetworkConnection? sender, TimeSpan decompTime);
    private delegate void MsgWriteUInt64Delegate(ref byte[] buf, ref int bitPos, ref int bitLength, ulong val);
    private delegate void MsgWriteBytesDelegate(ref byte[] buf, ref int bitPos, ref int bitLength, byte[] val, int pos, int length);
    private delegate void MsgWriteVarUInt32Delegate(ref byte[] buf, ref int bitPos, ref int bitLength, uint val);
    private delegate void MsgEnsureBufDelegate(ref byte[] buf, int numberOfBits);
    private delegate uint MsgReadUInt32Delegate(byte[] buf, ref int bitPos);
    private delegate ulong MsgReadUInt64Delegate(byte[] buf, ref int bitPos);
    private delegate uint MsgReadVarUInt32Delegate(byte[] buf, ref int bitPos);
    private delegate void NetBitReadBytesDelegate(byte[] source, int numberOfBytes, int bitOffset, byte[] destination, int destByteOffset);
    private delegate void StructWriteHelperDelegate(object obj, IWriteMessage msg, WriteOnlyBitField bitField);
    private delegate void StructReadHelperDelegate(object target, IReadMessage inc, ReadOnlyBitField bitField);
    private delegate IReadMessage? UnwrapSegmentReadMsgDelegate(IReadMessage inc, out int offset);

    private sealed class SegmentUnwrapSlot
    {
        public readonly Type MsgType;
        public readonly UnwrapSegmentReadMsgDelegate Unwrapper;

        public SegmentUnwrapSlot(Type msgType, UnwrapSegmentReadMsgDelegate unwrapper)
        {
            MsgType = msgType;
            Unwrapper = unwrapper;
        }
    }

    private sealed class FilteredPropBucket
    {
        public int CountAtCache = -1;
        public SerializableProperty[]? Editable;
        public SerializableProperty[]? InGameEditable;
        public SerializableProperty[]? ConditionallyEditable;
        public SerializableProperty[]? Serialize;
        public Dictionary<Type, SerializableProperty[]>? Others;
    }

    private static Type? nspType;
    private static Type? cachedVarType;
    private static Type? rwBehaviorGenericType;
    private static Type? rwReadDelGenericType;
    private static Type? rwWriteDelGenericType;
    private static Type? immArrayGenericType;
    private static Type? immMarshalType;
    private static MethodInfo? nspPurgeCacheMethod;
    private static MethodInfo? immAsArrayOpen;
    private static MethodInfo? immAsImmutableOpen;

    private static StoreCachedVarDelegate? storeCachedVar;
    private static Action<ReadOnlyBitField, byte[]>? setRbfBuffer;
    private static Func<ReadOnlyBitField, byte[]>? getRbfBuffer;
    private static InitReadOnlyMsgDelegate? initReadOnlyMsg;
    private static MsgWriteUInt64Delegate? msgWriteUInt64;
    private static MsgWriteBytesDelegate? msgWriteBytes;
    private static MsgWriteVarUInt32Delegate? msgWriteVarUInt32;
    private static MsgEnsureBufDelegate? msgEnsureBuf;
    private static MsgReadUInt32Delegate? msgReadUInt32;
    private static MsgReadUInt64Delegate? msgReadUInt64;
    private static MsgReadVarUInt32Delegate? msgReadVarUInt32;
    private static NetBitReadBytesDelegate? netBitReadBytes;
    private static Action<string>? debugConsoleLog;

    private static readonly object compileLock = new();
    private static readonly ConcurrentDictionary<Type, bool> compiledTypes = new();
    private static readonly ConcurrentDictionary<Type, StructWriteHelperDelegate> nestedWriters = new();
    private static readonly ConcurrentDictionary<Type, StructReadHelperDelegate> nestedReaders = new();
    private static readonly List<HashSet<int>> sparseEnumValidSets = new();
    private static readonly List<string> enumTypeNames = new();

    private static byte[][]? singleByteBitFields;

    private static readonly ConcurrentBag<List<byte>> bitFieldListPool = new();
    private static int bitFieldListPoolCount;
    [ThreadStatic] private static List<byte>? tlsBitFieldList;

    private static Type? lastCompiledType;
    private static Type? readOnlyMsgType;
    private static Type? segmentReadMsgOpenType;
    private static readonly ConcurrentDictionary<Type, UnwrapSegmentReadMsgDelegate?> segmentReadMsgUnwrappers = new();
    private static volatile SegmentUnwrapSlot? lastSegMsgUnwrapSlot;

    private static ConditionalWeakTable<Dictionary<Identifier, SerializableProperty>, FilteredPropBucket>? filteredPropsCache;
    private static Type? conditionallyEditableType;
    private static Func<Attribute, ISerializableEntity, bool>? callConditionallyEditableIsEditable;
    private static MethodInfo? spGetPropertiesOpen;
    private static MethodInfo? itemGetPropertiesOpen;
    private static MethodInfo? cachedSpGetPropertiesOpen;
    private static MethodInfo? cachedItemGetPropertiesOpen;
    private static int lastGetPropsRewriteCount;

    private static readonly ConcurrentBag<MemoryStream> memoryStreamPool = new();
    private static int memoryStreamPoolCount;

    private const int MaxPooledBitFieldLists = 16;
    private const int MaxPooledBitFieldCapacity = 64;
    private const int MaxPooledMemoryStreams = 8;
    private const int MaxPooledMemoryStreamCapacity = 131072;

    // Per-thread handoff between ReadAction and SetValue inside INetSerializableStruct.ReadInternal<T>.
    // Cleared immediately at the start of SetValue AND on OnUnpatched().
    [ThreadStatic] private static IReadMessage? pendingReadMsg;
    [ThreadStatic] private static ReadOnlyBitField? pendingReadBitField;

#if CLIENT
    private static readonly object afflictionCacheLock = new();
    private static Dictionary<uint, AfflictionPrefab>? afflictionByUintId;
    private static int cachedAfflictionPrefabCount = -1;
    private static bool clientReadTranspilerApplied;
    private static bool p2pForwardTranspilerApplied;
    private static bool sendIngameUpdateTranspilerApplied;
    private static bool itemClientEventReadTranspilerApplied;
    private static bool charReadStatusTranspilerApplied;
    private static bool campaignClientReadTranspilerApplied;
    private static MultiPlayerCampaign.NetFlags[]? cachedCampaignNetFlags;
    private static int cachedActionTypeCount;
    private static int cachedCauseOfDeathTypeCount;

    private static MethodBase? trackedLobbyToggleCampaignMode;
    private static MethodBase? trackedLobbyRefreshEnabled;
    private static MethodBase? trackedLobbyRefreshGameMode;
    private static bool canFastLobbyToggle;

    private static int lobbyToggleGen;
    private static LobbyToggleCache? lobbyToggleCache;

    private static MethodBase? trackedClientReadIngameUpdate;
    private static MethodBase? trackedSegTableReadServer;
    private static bool canFastReadIngame;
    private static bool canFastDecodeServerSeg;
    private static bool canFastDecodePosHeader;
    private static int serverSegMaxValue;
    private static int serverSegBitMask;

    private static Func<GameClient, ServerNetSegment, IReadMessage, float, bool>? callClientEntityEventManagerRead;
    private static Func<Entity, bool>? isServerPositionSyncCheck;
    private static Action<Entity, IReadMessage, float>? callClientReadPosition;
    private static ReadEntityPositionHeaderDelegate? fallbackReadEntityPositionHeader;
    private static Action<string>? debugConsoleThrowError;
    private static Action<string>? debugConsoleAddWarning;
    private static Func<List<ColoredText>?>? getDebugConsoleMessages;
    private static Action<string, string>? reportAnalyticsCriticalError;

    [ThreadStatic] private static Segment<ServerNetSegment>[]? tlsServerSegments;
    [ThreadStatic] private static PooledSegmentReadMsg? tlsServerSegMsg;
#elif SERVER
    private const int PosPrioFairnessInterval = 3;
    private const int PosPrioFairnessBatchSize = 2;

    private sealed class PosQueueFairnessState
    {
        public readonly Dictionary<Entity, float> PrevRestLastSent = new();
        public int StarveStreak;
    }

    private static bool clientWriteIngameTranspilerApplied;
    private static readonly HashSet<Entity> posPrioSeen = new(128);
    private static readonly List<Entity> posPrioSubs = new(4);
    private static readonly List<Entity> posPrioPlayers = new(16);
    private static readonly List<Entity> posPrioRest = new(128);
    private static readonly List<Entity> posPrioPromoted = new(PosPrioFairnessBatchSize);
    private static ConditionalWeakTable<Queue<Entity>, PosQueueFairnessState>? posPrioFairness;
#endif

    private static bool ensureBufTranspilerApplied;
    private static bool hullStatusReadTranspilerApplied;

    private static MethodBase? trackedGetProps;
    private static MethodBase? trackedWbfCtor;
    private static MethodBase? trackedWbfWriteBool;
    private static MethodBase? trackedWbfWriteInt;
    private static MethodBase? trackedWbfWriteFloat;
    private static MethodBase? trackedWbfWriteToMsg;
    private static MethodBase? trackedRbfCtor;
    private static MethodBase? trackedRbfReadBool;
    private static MethodBase? trackedRbfReadInt;
    private static MethodBase? trackedRbfReadFloat;
    private static MethodBase? trackedWomCtor;
    private static MethodBase? trackedWomPrepare;
    private static MethodBase? trackedRomCtor;
    private static MethodBase? trackedMsgWriteDouble;
    private static MethodBase? trackedMsgWriteString;
    private static MethodBase? trackedMsgReadSingle;
    private static MethodBase? trackedMsgReadDouble;
    private static MethodBase? trackedMsgReadString;
    private static MethodBase? trackedItemGetInGameEditableProps;

    private static bool canFastNetStruct;
    private static bool canFastWriteBitField;
    private static bool canFastReadBitField;
    private static bool canFastWomCtor;
    private static bool canFastWomPrepare;
    private static bool canFastRomCtor;
    private static bool canFastMsgWriteDouble;
    private static bool canFastMsgWriteString;
    private static bool canFastMsgReadSingle;
    private static bool canFastMsgReadDouble;
    private static bool canFastMsgReadString;
    private static bool canFastInGameEditableProps;

    private static bool patched;
    private static int patchedCount;

    internal static long CompiledStructTypes;
    internal static long FastBitFieldWrites;
    internal static long FastBitFieldReads;
    internal static long FastSegmentBitFieldReads;
    internal static long FastReadOnlyMsgInits;
    internal static long FastDeflateOps;
    internal static long FastWriteStrings;
    internal static long FastSerializablePropLookups;
#if CLIENT
    internal static long FastAfflictionLookups;
    internal static long FastClientHealthOps;
    internal static long FastP2PForwards;
    internal static long FastCampaignFlagWrites;
    internal static long FastLobbyToggleSkips;
    internal static long FastReadIngameUpdates;
#elif SERVER
    internal static long FastPosUpdateReorders;
#endif

    public string Name => "NetworkingOpt";
    public int PatchedCount => patchedCount;

    private static bool HasOnlyKnownPatches(MethodBase? method)
    {
        if (method == null) { return false; }
        Patches? info = Harmony.GetPatchInfo(method);
        if (info == null) { return true; }
        if (info.Transpilers.Count > 0 || info.Finalizers.Count > 0) { return false; }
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
        return true;
    }

    private static bool HasNoExternalTranspilers(MethodBase? method)
    {
        if (method == null) { return false; }
        Patches? info = Harmony.GetPatchInfo(method);
        if (info == null) { return true; }
        for (int i = 0; i < info.Transpilers.Count; i++)
        {
            if (!info.Transpilers[i].owner.StartsWith("BaroTurbo.", StringComparison.Ordinal))
            {
                return false;
            }
        }
        return true;
    }

    private static void RefreshExternalPatchSafety()
    {
        canFastNetStruct = HasOnlyKnownPatches(trackedGetProps);
        canFastWriteBitField = HasOnlyKnownPatches(trackedWbfCtor)
            && HasOnlyKnownPatches(trackedWbfWriteBool)
            && HasOnlyKnownPatches(trackedWbfWriteInt)
            && HasOnlyKnownPatches(trackedWbfWriteFloat)
            && HasOnlyKnownPatches(trackedWbfWriteToMsg);
        canFastReadBitField = HasOnlyKnownPatches(trackedRbfCtor)
            && HasOnlyKnownPatches(trackedRbfReadBool)
            && HasOnlyKnownPatches(trackedRbfReadInt)
            && HasOnlyKnownPatches(trackedRbfReadFloat);
        canFastWomCtor = HasOnlyKnownPatches(trackedWomCtor);
        canFastWomPrepare = HasOnlyKnownPatches(trackedWomPrepare);
        canFastRomCtor = HasOnlyKnownPatches(trackedRomCtor);
        canFastMsgWriteDouble = HasOnlyKnownPatches(trackedMsgWriteDouble);
        canFastMsgWriteString = HasOnlyKnownPatches(trackedMsgWriteString);
        canFastMsgReadSingle = HasOnlyKnownPatches(trackedMsgReadSingle);
        canFastMsgReadDouble = HasOnlyKnownPatches(trackedMsgReadDouble);
        canFastMsgReadString = HasOnlyKnownPatches(trackedMsgReadString);
        canFastInGameEditableProps = HasOnlyKnownPatches(trackedItemGetInGameEditableProps);
#if CLIENT
        canFastLobbyToggle = HasOnlyKnownPatches(trackedLobbyToggleCampaignMode)
            && HasOnlyKnownPatches(trackedLobbyRefreshEnabled)
            && HasOnlyKnownPatches(trackedLobbyRefreshGameMode);
        canFastReadIngame = HasOnlyKnownPatches(trackedClientReadIngameUpdate)
            && HasOnlyKnownPatches(trackedSegTableReadServer)
            && callClientEntityEventManagerRead != null
            && isServerPositionSyncCheck != null
            && callClientReadPosition != null
            && fallbackReadEntityPositionHeader != null;
#endif
    }

    public void Apply(Harmony harmony)
    {
        if (patched) { return; }

        int count = 0;

        try
        {
            Assembly baroAsm = typeof(GameMain).Assembly;

            Type? dcType = baroAsm.GetType("Barotrauma.DebugConsole");
            MethodInfo? mDcLog = dcType?.GetMethod("Log", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static, null, new[] { typeof(string) }, null);
            if (mDcLog != null)
            {
                debugConsoleLog = (Action<string>)Delegate.CreateDelegate(typeof(Action<string>), mDcLog);
            }

            var tables = new byte[128][];
            for (int i = 0; i < 128; i++)
            {
                tables[i] = new byte[] { (byte)(0x80 | i) };
            }
            singleByteBitFields = tables;

            // Discover NetSerializableProperties and System.Collections.Immutable via reflection
            // (zero compile-time reference to System.Collections.Immutable)
            nspType = baroAsm.GetType("Barotrauma.NetSerializableProperties");
            if (nspType != null)
            {
                cachedVarType = nspType.GetNestedType("CachedReflectedVariable", AF);
                rwBehaviorGenericType = nspType.GetNestedType("ReadWriteBehavior`1", AF);
                rwReadDelGenericType = rwBehaviorGenericType?.GetNestedType("ReadDelegate", AF);
                rwWriteDelGenericType = rwBehaviorGenericType?.GetNestedType("WriteDelegate", AF);
                nspPurgeCacheMethod = nspType.GetMethod("PurgeCache", AF);

                MethodInfo? mGetProps = nspType.GetMethod("GetPropertiesAndFields", AF, null, new[] { typeof(Type) }, null);
                if (mGetProps != null && cachedVarType != null && rwBehaviorGenericType != null && rwReadDelGenericType != null && rwWriteDelGenericType != null)
                {
                    Type retType = mGetProps.ReturnType;
                    if (retType.IsGenericType)
                    {
                        immArrayGenericType = retType.GetGenericTypeDefinition();
                        immMarshalType = immArrayGenericType.Assembly.GetType("System.Runtime.InteropServices.ImmutableCollectionsMarshal");
                        if (immMarshalType != null)
                        {
                            MethodInfo[] marshalMethods = immMarshalType.GetMethods(BindingFlags.Public | BindingFlags.Static);
                            for (int i = 0; i < marshalMethods.Length; i++)
                            {
                                MethodInfo mm = marshalMethods[i];
                                if (mm.Name == "AsArray" && mm.IsGenericMethodDefinition && mm.GetParameters().Length == 1)
                                {
                                    immAsArrayOpen = mm;
                                }
                                else if (mm.Name == "AsImmutableArray" && mm.IsGenericMethodDefinition && mm.GetParameters().Length == 1)
                                {
                                    immAsImmutableOpen = mm;
                                }
                            }
                        }
                    }

                    storeCachedVar = BuildStoreCachedVarDelegate(nspType, cachedVarType);
                    if (storeCachedVar != null)
                    {
                        nspPurgeCacheMethod?.Invoke(null, null);

                        trackedGetProps = mGetProps;
                        harmony.Patch(mGetProps, prefix: new HarmonyMethod(typeof(NetworkingOpt), nameof(Pre_GetPropertiesAndFields)) { priority = Priority.Last });
                        count++;

                        if (nspPurgeCacheMethod != null)
                        {
                            harmony.Patch(nspPurgeCacheMethod, postfix: new HarmonyMethod(typeof(NetworkingOpt), nameof(Post_PurgeCache)));
                            count++;
                        }
                    }
                }
            }

            if (immAsArrayOpen != null && immAsImmutableOpen != null)
            {
                BuildReadOnlyBitFieldAccessors();
            }

            if (setRbfBuffer != null && getRbfBuffer != null)
            {
                ConstructorInfo? rbfCtor = typeof(ReadOnlyBitField).GetConstructor(AF, null, new[] { typeof(IReadMessage) }, null);
                MethodInfo? rbfReadBool = typeof(ReadOnlyBitField).GetMethod(nameof(ReadOnlyBitField.ReadBoolean), AF, null, Type.EmptyTypes, null);
                MethodInfo? rbfReadInt = typeof(ReadOnlyBitField).GetMethod(nameof(ReadOnlyBitField.ReadInteger), AF, null, new[] { typeof(int), typeof(int) }, null);
                MethodInfo? rbfReadFloat = typeof(ReadOnlyBitField).GetMethod(nameof(ReadOnlyBitField.ReadFloat), AF, null, new[] { typeof(float), typeof(float), typeof(int) }, null);

                if (rbfCtor != null && rbfReadBool != null && rbfReadInt != null && rbfReadFloat != null)
                {
                    trackedRbfCtor = rbfCtor;
                    trackedRbfReadBool = rbfReadBool;
                    trackedRbfReadInt = rbfReadInt;
                    trackedRbfReadFloat = rbfReadFloat;

                    harmony.Patch(rbfCtor, prefix: new HarmonyMethod(typeof(NetworkingOpt), nameof(Pre_ReadOnlyBitField_Ctor)) { priority = Priority.Last });
                    harmony.Patch(rbfReadBool, prefix: new HarmonyMethod(typeof(NetworkingOpt), nameof(Pre_ReadOnlyBitField_ReadBoolean)) { priority = Priority.Last });
                    harmony.Patch(rbfReadInt, prefix: new HarmonyMethod(typeof(NetworkingOpt), nameof(Pre_ReadOnlyBitField_ReadInteger)) { priority = Priority.Last });
                    harmony.Patch(rbfReadFloat, prefix: new HarmonyMethod(typeof(NetworkingOpt), nameof(Pre_ReadOnlyBitField_ReadFloat)) { priority = Priority.Last });
                    count += 4;
                }
            }

            {
                ConstructorInfo? wbfCtor = typeof(WriteOnlyBitField).GetConstructor(AF, null, Type.EmptyTypes, null);
                MethodInfo? wbfWriteBool = typeof(WriteOnlyBitField).GetMethod(nameof(WriteOnlyBitField.WriteBoolean), AF, null, new[] { typeof(bool) }, null);
                MethodInfo? wbfWriteInt = typeof(WriteOnlyBitField).GetMethod(nameof(WriteOnlyBitField.WriteInteger), AF, null, new[] { typeof(int), typeof(int), typeof(int) }, null);
                MethodInfo? wbfWriteFloat = typeof(WriteOnlyBitField).GetMethod(nameof(WriteOnlyBitField.WriteFloat), AF, null, new[] { typeof(float), typeof(float), typeof(float), typeof(int) }, null);
                MethodInfo? wbfWriteToMsg = typeof(WriteOnlyBitField).GetMethod(nameof(WriteOnlyBitField.WriteToMessage), AF, null, new[] { typeof(IWriteMessage) }, null);

                if (wbfCtor != null && wbfWriteBool != null && wbfWriteInt != null && wbfWriteFloat != null && wbfWriteToMsg != null)
                {
                    trackedWbfCtor = wbfCtor;
                    trackedWbfWriteBool = wbfWriteBool;
                    trackedWbfWriteInt = wbfWriteInt;
                    trackedWbfWriteFloat = wbfWriteFloat;
                    trackedWbfWriteToMsg = wbfWriteToMsg;

                    harmony.Patch(wbfCtor, prefix: new HarmonyMethod(typeof(NetworkingOpt), nameof(Pre_WriteOnlyBitField_Ctor)) { priority = Priority.Last });
                    harmony.Patch(wbfWriteBool, prefix: new HarmonyMethod(typeof(NetworkingOpt), nameof(Pre_WriteOnlyBitField_WriteBoolean)) { priority = Priority.Last });
                    harmony.Patch(wbfWriteInt, prefix: new HarmonyMethod(typeof(NetworkingOpt), nameof(Pre_WriteOnlyBitField_WriteInteger)) { priority = Priority.Last });
                    harmony.Patch(wbfWriteFloat, prefix: new HarmonyMethod(typeof(NetworkingOpt), nameof(Pre_WriteOnlyBitField_WriteFloat)) { priority = Priority.Last });
                    harmony.Patch(wbfWriteToMsg, prefix: new HarmonyMethod(typeof(NetworkingOpt), nameof(Pre_WriteOnlyBitField_WriteToMessage)) { priority = Priority.Last });
                    count += 5;
                }
            }

            {
                ConstructorInfo? womCtor = typeof(WriteOnlyMessage).GetConstructor(AF, null, Type.EmptyTypes, null);
                if (womCtor != null)
                {
                    trackedWomCtor = womCtor;
                    harmony.Patch(womCtor, prefix: new HarmonyMethod(typeof(NetworkingOpt), nameof(Pre_WriteOnlyMessage_Ctor)) { priority = Priority.Last });
                    count++;
                }

                MethodInfo? womPrepare = typeof(WriteOnlyMessage).GetMethod(
                    nameof(WriteOnlyMessage.PrepareForSending),
                    AF,
                    null,
                    new[] { typeof(bool), typeof(bool).MakeByRefType(), typeof(int).MakeByRefType() },
                    null);
                if (womPrepare != null)
                {
                    trackedWomPrepare = womPrepare;
                    harmony.Patch(womPrepare, prefix: new HarmonyMethod(typeof(NetworkingOpt), nameof(Pre_WriteOnlyMessage_PrepareForSending)) { priority = Priority.Last });
                    count++;
                }
            }

            {
                Type? romType = baroAsm.GetType("Barotrauma.Networking.ReadOnlyMessage");
                readOnlyMsgType = romType;
                segmentReadMsgOpenType = baroAsm.GetType("Barotrauma.Networking.SegmentTableReader`1+SegmentReadMsg");
                if (romType != null)
                {
                    initReadOnlyMsg = BuildInitReadOnlyMsgDelegate(romType);
                    ConstructorInfo? romCtor = romType.GetConstructor(
                        AF,
                        null,
                        new[] { typeof(byte[]), typeof(bool), typeof(int), typeof(int), typeof(NetworkConnection) },
                        null);
                    if (romCtor != null && initReadOnlyMsg != null)
                    {
                        trackedRomCtor = romCtor;
                        harmony.Patch(romCtor, prefix: new HarmonyMethod(typeof(NetworkingOpt), nameof(Pre_ReadOnlyMessage_Ctor)) { priority = Priority.Last });
                        count++;
                    }
                }
            }

            {
                Type? mwType = baroAsm.GetType("Barotrauma.Networking.MsgWriter");
                Type? mrType = baroAsm.GetType("Barotrauma.Networking.MsgReader");
                if (mwType != null && mrType != null)
                {
                    MethodInfo? mEnsureBuf = mwType.GetMethod("EnsureBufferSize", AF);
                    if (mEnsureBuf != null && HasNoExternalTranspilers(mEnsureBuf))
                    {
                        ensureBufTranspilerApplied = false;
                        harmony.Patch(mEnsureBuf, transpiler: new HarmonyMethod(typeof(NetworkingOpt), nameof(Transpile_MsgWriter_EnsureBufferSize)));
                        if (ensureBufTranspilerApplied)
                        {
                            count++;
                        }
                    }

                    BuildMsgHelpers(mwType, mrType);

                    MethodInfo? mWriteDouble = mwType.GetMethod("WriteDouble", AF);
                    if (mWriteDouble != null && msgWriteUInt64 != null)
                    {
                        trackedMsgWriteDouble = mWriteDouble;
                        harmony.Patch(mWriteDouble, prefix: new HarmonyMethod(typeof(NetworkingOpt), nameof(Pre_MsgWriter_WriteDouble)) { priority = Priority.Last });
                        count++;
                    }

                    MethodInfo? mWriteString = mwType.GetMethod("WriteString", AF);
                    if (mWriteString != null && msgWriteVarUInt32 != null && msgEnsureBuf != null && msgWriteBytes != null)
                    {
                        trackedMsgWriteString = mWriteString;
                        harmony.Patch(mWriteString, prefix: new HarmonyMethod(typeof(NetworkingOpt), nameof(Pre_MsgWriter_WriteString)) { priority = Priority.Last });
                        count++;
                    }

                    MethodInfo? mReadSingle = mrType.GetMethod("ReadSingle", AF);
                    if (mReadSingle != null && msgReadUInt32 != null)
                    {
                        trackedMsgReadSingle = mReadSingle;
                        harmony.Patch(mReadSingle, prefix: new HarmonyMethod(typeof(NetworkingOpt), nameof(Pre_MsgReader_ReadSingle)) { priority = Priority.Last });
                        count++;
                    }

                    MethodInfo? mReadDouble = mrType.GetMethod("ReadDouble", AF);
                    if (mReadDouble != null && msgReadUInt64 != null)
                    {
                        trackedMsgReadDouble = mReadDouble;
                        harmony.Patch(mReadDouble, prefix: new HarmonyMethod(typeof(NetworkingOpt), nameof(Pre_MsgReader_ReadDouble)) { priority = Priority.Last });
                        count++;
                    }

                    MethodInfo? mReadString = mrType.GetMethod("ReadString", AF);
                    if (mReadString != null && msgReadVarUInt32 != null && netBitReadBytes != null)
                    {
                        trackedMsgReadString = mReadString;
                        harmony.Patch(mReadString, prefix: new HarmonyMethod(typeof(NetworkingOpt), nameof(Pre_MsgReader_ReadString)) { priority = Priority.Last });
                        count++;
                    }
                }
            }

            // SerializableProperty.GetProperties<T> & Item.GetProperties<T> caching.
            // IMPORTANT: Do NOT Harmony-patch SerializableProperty.GetProperties<T> or Item.GetProperties<T> directly!
            // On .NET 8 CoreCLR, reference-type generic instantiations (Editable, InGameEditable, ConditionallyEditable,
            // Serialize) share one __Canon JIT body; detouring a closed instantiation hijacks all other T values.
            // Instead, rewrite non-generic call sites to call our unpatched generic helpers and prefix GetInGameEditableProperties.
            {
                filteredPropsCache = new ConditionalWeakTable<Dictionary<Identifier, SerializableProperty>, FilteredPropBucket>();
                conditionallyEditableType = baroAsm.GetType("Barotrauma.ConditionallyEditable");
                if (conditionallyEditableType != null)
                {
                    callConditionallyEditableIsEditable = BuildConditionallyEditableInvoker(conditionallyEditableType);
                }
                spGetPropertiesOpen = typeof(SerializableProperty)
                    .GetMethods(BindingFlags.Public | BindingFlags.Static)
                    .FirstOrDefault(static m => m.Name == nameof(SerializableProperty.GetProperties)
                        && m.IsGenericMethodDefinition
                        && m.GetParameters().Length == 1);
                itemGetPropertiesOpen = typeof(Item)
                    .GetMethods(BindingFlags.Public | BindingFlags.Instance)
                    .FirstOrDefault(static m => m.Name == nameof(Item.GetProperties)
                        && m.IsGenericMethodDefinition
                        && m.GetParameters().Length == 0);
                cachedSpGetPropertiesOpen = typeof(NetworkingOpt)
                    .GetMethod(nameof(GetCachedProperties), BindingFlags.Public | BindingFlags.Static);
                cachedItemGetPropertiesOpen = typeof(NetworkingOpt)
                    .GetMethod(nameof(GetCachedItemProperties), BindingFlags.Public | BindingFlags.Static);

                MethodInfo? mGetInGameEditable = typeof(Item).GetMethod(
                    "GetInGameEditableProperties",
                    AF,
                    null,
                    new[] { typeof(bool) },
                    null);
                if (mGetInGameEditable != null)
                {
                    trackedItemGetInGameEditableProps = mGetInGameEditable;
                    harmony.Patch(
                        mGetInGameEditable,
                        prefix: new HarmonyMethod(typeof(NetworkingOpt), nameof(Pre_Item_GetInGameEditableProperties)) { priority = Priority.Last });
                    count++;
                }

                if (spGetPropertiesOpen != null && itemGetPropertiesOpen != null
                    && cachedSpGetPropertiesOpen != null && cachedItemGetPropertiesOpen != null)
                {
                    var getPropsCallers = new List<MethodBase?>
                    {
                        typeof(Item).GetMethod("WritePropertyChange", AF),
                        typeof(Item).GetMethod("ReadPropertyChange", AF),
                        typeof(SerializableProperty).GetMethod(nameof(SerializableProperty.SerializeProperties), AF),
                    };

#if CLIENT
                    getPropsCallers.Add(typeof(Item).GetMethod("CreateEditingHUD", AF, null, new[] { typeof(bool) }, null));
                    Type? cbCompType = baroAsm.GetType("Barotrauma.CircuitBoxComponent");
                    getPropsCallers.Add(cbCompType?.GetMethod("CreateEditingHUD", AF));
                    Type? seeType = baroAsm.GetType("Barotrauma.SerializableEntityEditor");
                    if (seeType != null)
                    {
                        foreach (ConstructorInfo ctor in seeType.GetConstructors(AF))
                        {
                            ParameterInfo[] ps = ctor.GetParameters();
                            if (ps.Length >= 3 && ps[1].ParameterType == typeof(ISerializableEntity) && ps[2].ParameterType == typeof(bool))
                            {
                                getPropsCallers.Add(ctor);
                            }
                        }
                    }
#elif SERVER
                    getPropsCallers.Add(typeof(Character).GetMethod("SyncInGameEditables", AF, null, new[] { typeof(Item) }, null));
#endif

                    for (int i = 0; i < getPropsCallers.Count; i++)
                    {
                        MethodBase? target = getPropsCallers[i];
                        if (target == null || !HasNoExternalTranspilers(target)) { continue; }
                        lastGetPropsRewriteCount = 0;
                        harmony.Patch(
                            target,
                            transpiler: new HarmonyMethod(typeof(NetworkingOpt), nameof(Transpile_RewriteGetPropertiesCalls)));
                        if (lastGetPropsRewriteCount > 0)
                        {
                            count++;
                        }
                    }
                }
            }

            {
                MethodInfo? mHullStatusRead = typeof(Hull).GetMethod(
                    "SharedStatusRead",
                    AF,
                    null,
                    new[] { typeof(IReadMessage), typeof(float).MakeByRefType(), typeof(Hull.NetworkFireSource[]).MakeByRefType() },
                    null);
                if (mHullStatusRead != null && HasNoExternalTranspilers(mHullStatusRead))
                {
                    hullStatusReadTranspilerApplied = false;
                    harmony.Patch(mHullStatusRead, transpiler: new HarmonyMethod(typeof(NetworkingOpt), nameof(Transpile_Hull_SharedStatusRead)));
                    if (hullStatusReadTranspilerApplied)
                    {
                        count++;
                    }
                }
            }

#if CLIENT
            {
                afflictionPrefabsRawDict = AccessTools.Field(typeof(PrefabCollection<AfflictionPrefab>), "prefabs")
                    ?.GetValue(AfflictionPrefab.Prefabs) as ConcurrentDictionary<Identifier, PrefabSelector<AfflictionPrefab>>;

                MethodInfo? mClientRead = typeof(CharacterHealth).GetMethod("ClientRead", AF, null, new[] { typeof(IReadMessage) }, null);
                if (mClientRead != null && HasNoExternalTranspilers(mClientRead))
                {
                    clientReadTranspilerApplied = false;
                    harmony.Patch(mClientRead, transpiler: new HarmonyMethod(typeof(NetworkingOpt), nameof(Transpile_CharacterHealth_ClientRead)));
                    if (clientReadTranspilerApplied)
                    {
                        count++;
                    }
                }

                Type? p2pOwnerType = baroAsm.GetType("Barotrauma.Networking.P2POwnerPeer");
                MethodInfo? mForward = p2pOwnerType?.GetMethod(
                    "ForwardToServerProcess",
                    AF,
                    null,
                    new[] { typeof(IWriteMessage) },
                    null);
                if (mForward != null && HasOnlyKnownPatches(mForward))
                {
                    p2pForwardTranspilerApplied = false;
                    harmony.Patch(mForward, transpiler: new HarmonyMethod(typeof(NetworkingOpt), nameof(Transpile_P2POwnerPeer_ForwardToServerProcess)));
                    if (p2pForwardTranspilerApplied)
                    {
                        count++;
                    }
                }

                cachedCampaignNetFlags = (MultiPlayerCampaign.NetFlags[])Enum.GetValues(typeof(MultiPlayerCampaign.NetFlags));
                Type? gameClientType = baroAsm.GetType("Barotrauma.Networking.GameClient");
                MethodInfo? mSendIngame = gameClientType?.GetMethod("SendIngameUpdate", AF, null, Type.EmptyTypes, null);
                if (mSendIngame != null && HasNoExternalTranspilers(mSendIngame))
                {
                    sendIngameUpdateTranspilerApplied = false;
                    harmony.Patch(mSendIngame, transpiler: new HarmonyMethod(typeof(NetworkingOpt), nameof(Transpile_GameClient_SendIngameUpdate)));
                    if (sendIngameUpdateTranspilerApplied)
                    {
                        count++;
                    }
                }

                MethodInfo? mToggleCampaign = typeof(NetLobbyScreen).GetMethod(
                    nameof(NetLobbyScreen.ToggleCampaignMode),
                    AF,
                    null,
                    new[] { typeof(bool) },
                    null);
                MethodInfo? mRefreshEnabled = typeof(NetLobbyScreen).GetMethod(
                    nameof(NetLobbyScreen.RefreshEnabledElements),
                    AF,
                    null,
                    Type.EmptyTypes,
                    null);
                MethodInfo? mRefreshGameMode = typeof(NetLobbyScreen).GetMethod(
                    "RefreshGameModeContent",
                    AF,
                    null,
                    Type.EmptyTypes,
                    null);
                if (mToggleCampaign != null && mRefreshEnabled != null && mRefreshGameMode != null)
                {
                    trackedLobbyToggleCampaignMode = mToggleCampaign;
                    trackedLobbyRefreshEnabled = mRefreshEnabled;
                    trackedLobbyRefreshGameMode = mRefreshGameMode;
                    ResetLobbyToggleCache();
                    lobbyToggleGen = 0;

                    harmony.Patch(
                        mToggleCampaign,
                        prefix: new HarmonyMethod(typeof(NetworkingOpt), nameof(Pre_NetLobbyScreen_ToggleCampaignMode)) { priority = Priority.Last },
                        postfix: new HarmonyMethod(typeof(NetworkingOpt), nameof(Post_NetLobbyScreen_ToggleCampaignMode)) { priority = Priority.Last });
                    count++;

                    var bumpPostfix = new HarmonyMethod(typeof(NetworkingOpt), nameof(Post_BumpLobbyToggleGen));
                    MethodBase?[] invalidators =
                    {
                        typeof(NetLobbyScreen).GetMethod(nameof(NetLobbyScreen.Select), AF, null, Type.EmptyTypes, null),
                        typeof(NetLobbyScreen).GetMethod(nameof(NetLobbyScreen.UpdateSubList), AF, null, new[] { typeof(GUIComponent), typeof(IEnumerable<SubmarineInfo>) }, null),
                        typeof(GameClient).GetMethod("ReadPermissions", AF, null, new[] { typeof(IReadMessage) }, null),
                        typeof(ServerSettings).GetMethod(nameof(ServerSettings.ClientRead), AF, null, new[] { typeof(IReadMessage) }, null),
                        typeof(MultiPlayerCampaign).GetMethod(nameof(MultiPlayerCampaign.LoadState), AF, null, new[] { typeof(string) }, null),
                        typeof(MultiPlayerCampaign).GetMethod(nameof(MultiPlayerCampaign.StartCampaignSetup), AF, null, new[] { typeof(List<CampaignMode.SaveInfo>) }, null),
                    };
                    for (int i = 0; i < invalidators.Length; i++)
                    {
                        if (invalidators[i] != null)
                        {
                            harmony.Patch(invalidators[i], postfix: bumpPostfix);
                            count++;
                        }
                    }
                }

                MethodInfo? mReadIngame = typeof(GameClient).GetMethod("ReadIngameUpdate", AF, null, new[] { typeof(IReadMessage) }, null);
                Type? segReaderOpen = baroAsm.GetType("Barotrauma.Networking.SegmentTableReader`1");
                MethodInfo? mSegReadServer = segReaderOpen?.MakeGenericType(typeof(ServerNetSegment)).GetMethod("Read", AF);
                if (mReadIngame != null && mSegReadServer != null && BuildReadIngameHelpers(baroAsm))
                {
                    trackedClientReadIngameUpdate = mReadIngame;
                    trackedSegTableReadServer = mSegReadServer;
                    harmony.Patch(
                        mReadIngame,
                        prefix: new HarmonyMethod(typeof(NetworkingOpt), nameof(Pre_GameClient_ReadIngameUpdate)) { priority = Priority.Last });
                    count++;
                }

                cachedActionTypeCount = Enum.GetValues(typeof(ActionType)).Length;
                MethodInfo? mItemClientEventRead = typeof(Item).GetMethod(
                    nameof(Item.ClientEventRead),
                    AF,
                    null,
                    new[] { typeof(IReadMessage), typeof(float) },
                    null);
                if (mItemClientEventRead != null && cachedActionTypeCount > 0 && HasNoExternalTranspilers(mItemClientEventRead))
                {
                    itemClientEventReadTranspilerApplied = false;
                    harmony.Patch(mItemClientEventRead, transpiler: new HarmonyMethod(typeof(NetworkingOpt), nameof(Transpile_Item_ClientEventRead)));
                    if (itemClientEventReadTranspilerApplied)
                    {
                        count++;
                    }
                }

                cachedCauseOfDeathTypeCount = Enum.GetValues(typeof(CauseOfDeathType)).Length;
                MethodInfo? mCharReadStatus = typeof(Character).GetMethod(
                    "ReadStatus",
                    AF,
                    null,
                    new[] { typeof(IReadMessage) },
                    null);
                if (mCharReadStatus != null && cachedCauseOfDeathTypeCount > 0 && HasNoExternalTranspilers(mCharReadStatus))
                {
                    charReadStatusTranspilerApplied = false;
                    harmony.Patch(mCharReadStatus, transpiler: new HarmonyMethod(typeof(NetworkingOpt), nameof(Transpile_Character_ReadStatus)));
                    if (charReadStatusTranspilerApplied)
                    {
                        count++;
                    }
                }

                MethodInfo? mCampClientRead = typeof(MultiPlayerCampaign).GetMethod(
                    nameof(MultiPlayerCampaign.ClientRead),
                    AF,
                    null,
                    new[] { typeof(IReadMessage) },
                    null);
                if (mCampClientRead != null && HasNoExternalTranspilers(mCampClientRead))
                {
                    campaignClientReadTranspilerApplied = false;
                    harmony.Patch(mCampClientRead, transpiler: new HarmonyMethod(typeof(NetworkingOpt), nameof(Transpile_MultiPlayerCampaign_ClientRead)));
                    if (campaignClientReadTranspilerApplied)
                    {
                        count++;
                    }
                }
            }
#elif SERVER
            {
                MethodInfo? mClientWriteIngame = typeof(GameServer).GetMethod(
                    "ClientWriteIngame",
                    BindingFlags.NonPublic | BindingFlags.Instance,
                    null,
                    new[] { typeof(Client) },
                    null);
                if (mClientWriteIngame != null && HasNoExternalTranspilers(mClientWriteIngame))
                {
                    clientWriteIngameTranspilerApplied = false;
                    harmony.Patch(mClientWriteIngame, transpiler: new HarmonyMethod(typeof(NetworkingOpt), nameof(Transpile_GameServer_ClientWriteIngame)));
                    if (clientWriteIngameTranspilerApplied)
                    {
                        count++;
                    }
                }
            }
#endif
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.LogWarning($"NetworkingOpt bind failed: {ex.Message}");
        }

        RefreshExternalPatchSafety();
        patchedCount = count;
        patched = count > 0;
    }

    public void OnUnpatched()
    {
        // CRITICAL for collectible AssemblyLoadContext unload:
        // Purge vanilla NetSerializableProperties.CachedVariables so Barotrauma.dll holds
        // ZERO references to our DynamicMethod/delegate instances!
        try
        {
            nspPurgeCacheMethod?.Invoke(null, null);
        }
        catch { }

        patched = false;
        patchedCount = 0;

        canFastNetStruct = false;
        canFastWriteBitField = false;
        canFastReadBitField = false;
        canFastWomCtor = false;
        canFastWomPrepare = false;
        canFastRomCtor = false;
        canFastMsgWriteDouble = false;
        canFastMsgWriteString = false;
        canFastMsgReadSingle = false;
        canFastMsgReadDouble = false;
        canFastMsgReadString = false;
        canFastInGameEditableProps = false;

        trackedGetProps = null;
        trackedWbfCtor = null;
        trackedWbfWriteBool = null;
        trackedWbfWriteInt = null;
        trackedWbfWriteFloat = null;
        trackedWbfWriteToMsg = null;
        trackedRbfCtor = null;
        trackedRbfReadBool = null;
        trackedRbfReadInt = null;
        trackedRbfReadFloat = null;
        trackedWomCtor = null;
        trackedWomPrepare = null;
        trackedRomCtor = null;
        trackedMsgWriteDouble = null;
        trackedMsgWriteString = null;
        trackedMsgReadSingle = null;
        trackedMsgReadDouble = null;
        trackedMsgReadString = null;
        trackedItemGetInGameEditableProps = null;

        lock (compileLock)
        {
            compiledTypes.Clear();
            nestedWriters.Clear();
            nestedReaders.Clear();
            sparseEnumValidSets.Clear();
            enumTypeNames.Clear();
        }

        singleByteBitFields = null;

        while (bitFieldListPool.TryTake(out _)) { }
        Interlocked.Exchange(ref bitFieldListPoolCount, 0);
        tlsBitFieldList = null;
        lastCompiledType = null;
        readOnlyMsgType = null;
        segmentReadMsgOpenType = null;
        segmentReadMsgUnwrappers.Clear();
        lastSegMsgUnwrapSlot = null;

        // Clear all ConditionalWeakTable entries explicitly so Barotrauma's cached property
        // dictionaries hold zero dependent handles to our FilteredPropBucket type during ALC unload.
        filteredPropsCache?.Clear();
        filteredPropsCache = null;
        conditionallyEditableType = null;
        callConditionallyEditableIsEditable = null;
        spGetPropertiesOpen = null;
        itemGetPropertiesOpen = null;
        cachedSpGetPropertiesOpen = null;
        cachedItemGetPropertiesOpen = null;
        lastGetPropsRewriteCount = 0;

        while (memoryStreamPool.TryTake(out MemoryStream? ms))
        {
            try { ms.Dispose(); } catch { }
        }
        Interlocked.Exchange(ref memoryStreamPoolCount, 0);

        pendingReadMsg = null;
        pendingReadBitField = null;

        nspType = null;
        cachedVarType = null;
        rwBehaviorGenericType = null;
        rwReadDelGenericType = null;
        rwWriteDelGenericType = null;
        immArrayGenericType = null;
        immMarshalType = null;
        nspPurgeCacheMethod = null;
        immAsArrayOpen = null;
        immAsImmutableOpen = null;

        storeCachedVar = null;
        setRbfBuffer = null;
        getRbfBuffer = null;
        initReadOnlyMsg = null;
        msgWriteUInt64 = null;
        msgWriteBytes = null;
        msgWriteVarUInt32 = null;
        msgEnsureBuf = null;
        msgReadUInt32 = null;
        msgReadUInt64 = null;
        msgReadVarUInt32 = null;
        netBitReadBytes = null;
        debugConsoleLog = null;
        ensureBufTranspilerApplied = false;
        hullStatusReadTranspilerApplied = false;

#if CLIENT
        lock (afflictionCacheLock)
        {
            afflictionByUintId = null;
            cachedAfflictionPrefabCount = -1;
        }
        afflictionPrefabsRawDict = null;
        clientReadTranspilerApplied = false;
        p2pForwardTranspilerApplied = false;
        sendIngameUpdateTranspilerApplied = false;
        itemClientEventReadTranspilerApplied = false;
        charReadStatusTranspilerApplied = false;
        campaignClientReadTranspilerApplied = false;
        cachedCampaignNetFlags = null;
        cachedActionTypeCount = 0;
        cachedCauseOfDeathTypeCount = 0;

        canFastLobbyToggle = false;
        trackedLobbyToggleCampaignMode = null;
        trackedLobbyRefreshEnabled = null;
        trackedLobbyRefreshGameMode = null;
        ResetLobbyToggleCache();
        lobbyToggleGen = 0;

        canFastReadIngame = false;
        canFastDecodeServerSeg = false;
        canFastDecodePosHeader = false;
        serverSegMaxValue = 0;
        serverSegBitMask = 0;
        trackedClientReadIngameUpdate = null;
        trackedSegTableReadServer = null;
        callClientEntityEventManagerRead = null;
        isServerPositionSyncCheck = null;
        callClientReadPosition = null;
        fallbackReadEntityPositionHeader = null;
        debugConsoleThrowError = null;
        debugConsoleAddWarning = null;
        getDebugConsoleMessages = null;
        reportAnalyticsCriticalError = null;
        tlsServerSegments = null;
        tlsServerSegMsg?.Clear();
        tlsServerSegMsg = null;
#elif SERVER
        clientWriteIngameTranspilerApplied = false;
        posPrioSeen.Clear();
        posPrioSubs.Clear();
        posPrioPlayers.Clear();
        posPrioRest.Clear();
        posPrioPromoted.Clear();
        posPrioFairness?.Clear();
        posPrioFairness = null;
#endif
    }

    public void ResetCounters()
    {
        Interlocked.Exchange(ref CompiledStructTypes, 0);
        Interlocked.Exchange(ref FastBitFieldWrites, 0);
        Interlocked.Exchange(ref FastBitFieldReads, 0);
        Interlocked.Exchange(ref FastSegmentBitFieldReads, 0);
        Interlocked.Exchange(ref FastReadOnlyMsgInits, 0);
        Interlocked.Exchange(ref FastDeflateOps, 0);
        Interlocked.Exchange(ref FastWriteStrings, 0);
        Interlocked.Exchange(ref FastSerializablePropLookups, 0);
#if CLIENT
        Interlocked.Exchange(ref FastAfflictionLookups, 0);
        Interlocked.Exchange(ref FastClientHealthOps, 0);
        Interlocked.Exchange(ref FastP2PForwards, 0);
        Interlocked.Exchange(ref FastCampaignFlagWrites, 0);
        Interlocked.Exchange(ref FastLobbyToggleSkips, 0);
        Interlocked.Exchange(ref FastReadIngameUpdates, 0);
#elif SERVER
        Interlocked.Exchange(ref FastPosUpdateReorders, 0);
#endif
    }

    public void OnRoundBoundary()
    {
        if (patched)
        {
            RefreshExternalPatchSafety();
        }
#if CLIENT
        ResetLobbyToggleCache();
        lock (afflictionCacheLock)
        {
            afflictionByUintId = null;
            cachedAfflictionPrefabCount = -1;
        }
#elif SERVER
        posPrioSeen.Clear();
        posPrioSubs.Clear();
        posPrioPlayers.Clear();
        posPrioRest.Clear();
        posPrioPromoted.Clear();
        posPrioFairness?.Clear();
        posPrioFairness = null;
#endif
    }

    public string GetSummary()
    {
#if CLIENT
        return $"structs={CompiledStructTypes}, bfW={FastBitFieldWrites:N0}, bfR={FastBitFieldReads:N0}, segBfR={FastSegmentBitFieldReads:N0}, rom={FastReadOnlyMsgInits:N0}, deflate={FastDeflateOps:N0}, strW={FastWriteStrings:N0}, serProp={FastSerializablePropLookups:N0}, p2pFwd={FastP2PForwards:N0}, affLookup={FastAfflictionLookups:N0}, chHealth={FastClientHealthOps:N0}, campFlags={FastCampaignFlagWrites:N0}, lobbyToggleSkip={FastLobbyToggleSkips:N0}, readIngameFast={FastReadIngameUpdates:N0}";
#else
        return $"structs={CompiledStructTypes}, bfW={FastBitFieldWrites:N0}, bfR={FastBitFieldReads:N0}, segBfR={FastSegmentBitFieldReads:N0}, rom={FastReadOnlyMsgInits:N0}, deflate={FastDeflateOps:N0}, strW={FastWriteStrings:N0}, serProp={FastSerializablePropLookups:N0}, posPrio={FastPosUpdateReorders:N0} (cwiT={clientWriteIngameTranspilerApplied})";
#endif
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static List<byte> RentBitFieldList()
    {
        List<byte>? tls = tlsBitFieldList;
        if (tls != null)
        {
            tlsBitFieldList = null;
            return tls;
        }
        if (bitFieldListPool.TryTake(out List<byte>? list))
        {
            Interlocked.Decrement(ref bitFieldListPoolCount);
            return list;
        }
        return new List<byte>(4);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ReturnBitFieldList(List<byte>? list)
    {
        if (list == null || list.Capacity > MaxPooledBitFieldCapacity) { return; }
        list.Clear();
        if (tlsBitFieldList == null)
        {
            tlsBitFieldList = list;
            return;
        }
        if (Interlocked.Increment(ref bitFieldListPoolCount) <= MaxPooledBitFieldLists)
        {
            bitFieldListPool.Add(list);
        }
        else
        {
            Interlocked.Decrement(ref bitFieldListPoolCount);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static MemoryStream RentMemoryStream()
    {
        if (memoryStreamPool.TryTake(out MemoryStream? ms))
        {
            Interlocked.Decrement(ref memoryStreamPoolCount);
            ms.Position = 0;
            ms.SetLength(0);
            return ms;
        }
        return new MemoryStream(2048);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ReturnMemoryStream(MemoryStream ms)
    {
        if (ms.Capacity > MaxPooledMemoryStreamCapacity)
        {
            ms.Dispose();
            return;
        }
        if (Interlocked.Increment(ref memoryStreamPoolCount) <= MaxPooledMemoryStreams)
        {
            ms.Position = 0;
            ms.SetLength(0);
            memoryStreamPool.Add(ms);
        }
        else
        {
            Interlocked.Decrement(ref memoryStreamPoolCount);
            ms.Dispose();
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int BitsToHoldUInt(uint value)
        => value == 0u ? 1 : 32 - System.Numerics.BitOperations.LeadingZeroCount(value);

    private static StoreCachedVarDelegate? BuildStoreCachedVarDelegate(Type nspT, Type cachedVarT)
    {
        FieldInfo? cachedVarsField = nspT.GetField("CachedVariables", AF);
        if (cachedVarsField == null || immAsImmutableOpen == null || immArrayGenericType == null) { return null; }

        MethodInfo asImm = immAsImmutableOpen.MakeGenericMethod(cachedVarT);
        Type expectedImmArrType = immArrayGenericType.MakeGenericType(cachedVarT);
        Type expectedDictType = typeof(Dictionary<,>).MakeGenericType(typeof(Type), expectedImmArrType);
        if (cachedVarsField.FieldType != expectedDictType || asImm.ReturnType != expectedImmArrType) { return null; }

        MethodInfo? setItem = expectedDictType.GetMethod("set_Item", BindingFlags.Public | BindingFlags.Instance, null, new[] { typeof(Type), expectedImmArrType }, null);
        if (setItem == null) { return null; }

        var dm = new DynamicMethod(
            "BaroTurbo_StoreCachedVar",
            typeof(void),
            new[] { typeof(Type), typeof(object) },
            nspT,
            skipVisibility: true);

        ILGenerator il = dm.GetILGenerator();
        LocalBuilder arrLoc = il.DeclareLocal(cachedVarT.MakeArrayType());

        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Newarr, cachedVarT);
        il.Emit(OpCodes.Stloc, arrLoc);
        il.Emit(OpCodes.Ldloc, arrLoc);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Unbox_Any, cachedVarT);
        il.Emit(OpCodes.Stelem, cachedVarT);

        il.Emit(OpCodes.Ldsfld, cachedVarsField);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldloc, arrLoc);
        il.Emit(OpCodes.Call, asImm);
        il.Emit(OpCodes.Callvirt, setItem);
        il.Emit(OpCodes.Ret);

        return (StoreCachedVarDelegate)dm.CreateDelegate(typeof(StoreCachedVarDelegate));
    }

    private static void BuildReadOnlyBitFieldAccessors()
    {
        FieldInfo? bufField = typeof(ReadOnlyBitField).GetField("buffer", AF);
        if (bufField == null || immAsArrayOpen == null || immAsImmutableOpen == null || immArrayGenericType == null) { return; }

        Type expectedImmByteArr = immArrayGenericType.MakeGenericType(typeof(byte));
        if (bufField.FieldType != expectedImmByteArr) { return; }

        MethodInfo asImmByte = immAsImmutableOpen.MakeGenericMethod(typeof(byte));
        MethodInfo asArrByte = immAsArrayOpen.MakeGenericMethod(typeof(byte));
        if (asImmByte.ReturnType != expectedImmByteArr || asArrByte.ReturnType != typeof(byte[])) { return; }

        var dmSet = new DynamicMethod(
            "BaroTurbo_SetRbfBuffer",
            typeof(void),
            new[] { typeof(ReadOnlyBitField), typeof(byte[]) },
            typeof(ReadOnlyBitField),
            skipVisibility: true);
        ILGenerator ilSet = dmSet.GetILGenerator();
        ilSet.Emit(OpCodes.Ldarg_0);
        ilSet.Emit(OpCodes.Ldarg_1);
        ilSet.Emit(OpCodes.Call, asImmByte);
        ilSet.Emit(OpCodes.Stfld, bufField);
        ilSet.Emit(OpCodes.Ret);
        setRbfBuffer = (Action<ReadOnlyBitField, byte[]>)dmSet.CreateDelegate(typeof(Action<ReadOnlyBitField, byte[]>));

        var dmGet = new DynamicMethod(
            "BaroTurbo_GetRbfBuffer",
            typeof(byte[]),
            new[] { typeof(ReadOnlyBitField) },
            typeof(ReadOnlyBitField),
            skipVisibility: true);
        ILGenerator ilGet = dmGet.GetILGenerator();
        ilGet.Emit(OpCodes.Ldarg_0);
        ilGet.Emit(OpCodes.Ldfld, bufField);
        ilGet.Emit(OpCodes.Call, asArrByte);
        ilGet.Emit(OpCodes.Ret);
        getRbfBuffer = (Func<ReadOnlyBitField, byte[]>)dmGet.CreateDelegate(typeof(Func<ReadOnlyBitField, byte[]>));
    }

    private static InitReadOnlyMsgDelegate? BuildInitReadOnlyMsgDelegate(Type romType)
    {
        FieldInfo? fBuf = romType.GetField("<Buffer>k__BackingField", AF);
        FieldInfo? fLen = romType.GetField("lengthBits", AF);
        FieldInfo? fSeek = romType.GetField("seekPos", AF);
        FieldInfo? fSender = romType.GetField("<Sender>k__BackingField", AF);
        FieldInfo? fDecomp = romType.GetField("<DecompressionTime>k__BackingField", AF);
        if (fBuf == null || fBuf.FieldType != typeof(byte[])
            || fLen == null || fLen.FieldType != typeof(int)
            || fSeek == null || fSeek.FieldType != typeof(int)
            || fSender == null || fSender.FieldType != typeof(NetworkConnection)
            || fDecomp == null || fDecomp.FieldType != typeof(TimeSpan))
        {
            return null;
        }

        var dm = new DynamicMethod(
            "BaroTurbo_InitReadOnlyMsg",
            typeof(void),
            new[] { typeof(object), typeof(byte[]), typeof(int), typeof(NetworkConnection), typeof(TimeSpan) },
            romType,
            skipVisibility: true);

        ILGenerator il = dm.GetILGenerator();
        LocalBuilder locInst = il.DeclareLocal(romType);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Castclass, romType);
        il.Emit(OpCodes.Stloc, locInst);

        il.Emit(OpCodes.Ldloc, locInst);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Stfld, fBuf);

        il.Emit(OpCodes.Ldloc, locInst);
        il.Emit(OpCodes.Ldarg_2);
        il.Emit(OpCodes.Stfld, fLen);

        il.Emit(OpCodes.Ldloc, locInst);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Stfld, fSeek);

        il.Emit(OpCodes.Ldloc, locInst);
        il.Emit(OpCodes.Ldarg_3);
        il.Emit(OpCodes.Stfld, fSender);

        il.Emit(OpCodes.Ldloc, locInst);
        il.Emit(OpCodes.Ldarg_S, (byte)4);
        il.Emit(OpCodes.Stfld, fDecomp);

        il.Emit(OpCodes.Ret);
        return (InitReadOnlyMsgDelegate)dm.CreateDelegate(typeof(InitReadOnlyMsgDelegate));
    }

    private static void BuildMsgHelpers(Type mwType, Type mrType)
    {
        MethodInfo? mWriteU64 = mwType.GetMethod("WriteUInt64", AF);
        if (mWriteU64 != null)
        {
            msgWriteUInt64 = (MsgWriteUInt64Delegate)Delegate.CreateDelegate(typeof(MsgWriteUInt64Delegate), mWriteU64);
        }

        MethodInfo? mWriteBytes = mwType.GetMethod("WriteBytes", AF);
        if (mWriteBytes != null)
        {
            msgWriteBytes = (MsgWriteBytesDelegate)Delegate.CreateDelegate(typeof(MsgWriteBytesDelegate), mWriteBytes);
        }

        MethodInfo? mWriteVarU32 = mwType.GetMethod("WriteVariableUInt32", AF);
        if (mWriteVarU32 != null)
        {
            msgWriteVarUInt32 = (MsgWriteVarUInt32Delegate)Delegate.CreateDelegate(typeof(MsgWriteVarUInt32Delegate), mWriteVarU32);
        }

        MethodInfo? mEnsureBuf = mwType.GetMethod("EnsureBufferSize", AF);
        if (mEnsureBuf != null)
        {
            msgEnsureBuf = (MsgEnsureBufDelegate)Delegate.CreateDelegate(typeof(MsgEnsureBufDelegate), mEnsureBuf);
        }

        MethodInfo? mReadU32 = mrType.GetMethod("ReadUInt32", AF);
        if (mReadU32 != null)
        {
            msgReadUInt32 = (MsgReadUInt32Delegate)Delegate.CreateDelegate(typeof(MsgReadUInt32Delegate), mReadU32);
        }

        MethodInfo? mReadU64 = mrType.GetMethod("ReadUInt64", AF);
        if (mReadU64 != null)
        {
            msgReadUInt64 = (MsgReadUInt64Delegate)Delegate.CreateDelegate(typeof(MsgReadUInt64Delegate), mReadU64);
        }

        MethodInfo? mReadVarU32 = mrType.GetMethod("ReadVariableUInt32", AF);
        if (mReadVarU32 != null)
        {
            msgReadVarUInt32 = (MsgReadVarUInt32Delegate)Delegate.CreateDelegate(typeof(MsgReadVarUInt32Delegate), mReadVarU32);
        }

        Assembly[] loaded = AppDomain.CurrentDomain.GetAssemblies();
        for (int i = 0; i < loaded.Length; i++)
        {
            Type? nbw = loaded[i].GetType("Lidgren.Network.NetBitWriter");
            if (nbw != null)
            {
                MethodInfo? mNbReadBytes = nbw.GetMethod(
                    "ReadBytes",
                    BindingFlags.Public | BindingFlags.Static,
                    null,
                    new[] { typeof(byte[]), typeof(int), typeof(int), typeof(byte[]), typeof(int) },
                    null);
                if (mNbReadBytes != null)
                {
                    netBitReadBytes = (NetBitReadBytesDelegate)Delegate.CreateDelegate(typeof(NetBitReadBytesDelegate), mNbReadBytes);
                }
                break;
            }
        }
    }

    private static bool Pre_WriteOnlyBitField_Ctor(WriteOnlyBitField __instance)
    {
        if (!canFastWriteBitField) { return true; }
        WbfBuffer(__instance) = RentBitFieldList();
        WbfIndex(__instance) = 0;
        WbfDisposed(__instance) = false;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void FastBitFieldWriteBool(WriteOnlyBitField bf, bool b)
    {
        if (WbfDisposed(bf)) { throw new ObjectDisposedException(nameof(WriteOnlyBitField)); }
        List<byte> buf = WbfBuffer(bf)!;
        int idx = WbfIndex(bf);
        int byteIdx = idx / 7;
        int bitIdx = idx - byteIdx * 7;
        if (byteIdx >= buf.Count)
        {
            buf.Add(b ? (byte)(1u << bitIdx) : (byte)0);
        }
        else if (b)
        {
            Span<byte> span = CollectionsMarshal.AsSpan(buf);
            span[byteIdx] |= (byte)(1u << bitIdx);
        }
        WbfIndex(bf) = idx + 1;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void FastBitFieldWriteBits(WriteOnlyBitField bf, uint writeValue, int numberOfBits)
    {
        if (WbfDisposed(bf)) { throw new ObjectDisposedException(nameof(WriteOnlyBitField)); }
        if (numberOfBits <= 0) { return; }

        List<byte> buf = WbfBuffer(bf)!;
        int idx = WbfIndex(bf);
        int byteIdx = idx / 7;
        int bitIdx = idx - byteIdx * 7;
        int endIdx = idx + numberOfBits;
        int neededBytes = (endIdx + 6) / 7;

        while (buf.Count < neededBytes)
        {
            buf.Add(0);
        }

        Span<byte> span = CollectionsMarshal.AsSpan(buf);
        int remaining = numberOfBits;
        while (remaining > 0)
        {
            int take = 7 - bitIdx;
            if (take > remaining) { take = remaining; }
            uint mask = (1u << take) - 1u;
            span[byteIdx] |= (byte)((writeValue & mask) << bitIdx);
            writeValue >>= take;
            remaining -= take;
            byteIdx++;
            bitIdx = 0;
        }

        WbfIndex(bf) = endIdx;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void FastBitFieldWriteFloat(WriteOnlyBitField bf, float value, float min, float max, int numberOfBits)
    {
        float range = max - min;
        float unit = (value - min) / range;
        uint maxVal = (1u << numberOfBits) - 1u;
        uint writeValue = (uint)(maxVal * unit);
        FastBitFieldWriteBits(bf, writeValue, numberOfBits);
    }

    private static bool Pre_WriteOnlyBitField_WriteBoolean(WriteOnlyBitField __instance, bool b)
    {
        if (!canFastWriteBitField) { return true; }
        FastBitFieldWriteBool(__instance, b);
        return false;
    }

    private static bool Pre_WriteOnlyBitField_WriteInteger(WriteOnlyBitField __instance, int value, int min, int max)
    {
        if (!canFastWriteBitField) { return true; }
        uint range = (uint)(max - min);
        int numberOfBits = BitsToHoldUInt(range);
        FastBitFieldWriteBits(__instance, (uint)(value - min), numberOfBits);
        return false;
    }

    private static bool Pre_WriteOnlyBitField_WriteFloat(WriteOnlyBitField __instance, float value, float min, float max, int numberOfBits)
    {
        if (!canFastWriteBitField) { return true; }
        FastBitFieldWriteFloat(__instance, value, min, max, numberOfBits);
        return false;
    }

    private static bool Pre_WriteOnlyBitField_WriteToMessage(WriteOnlyBitField __instance, IWriteMessage msg)
    {
        if (!canFastWriteBitField) { return true; }
        if (WbfDisposed(__instance)) { throw new ObjectDisposedException(nameof(WriteOnlyBitField)); }

        FastBitFieldWrites++;
        List<byte>? buf = WbfBuffer(__instance);
        int count = buf?.Count ?? 0;

        if (count == 0)
        {
            msg.WriteByte(0x80);
        }
        else if (count == 1)
        {
            msg.WriteByte((byte)(buf![0] | 0x80));
        }
        else
        {
            Span<byte> span = CollectionsMarshal.AsSpan(buf!);
            span[count - 1] |= 0x80;
            if (msg is WriteOnlyMessage wom && (WomSeekPos(wom) & 7) == 0)
            {
                int bytePos = WomSeekPos(wom) >> 3;
                int endBits = WomSeekPos(wom) + count * 8;
                ref byte[] dst = ref WomBuf(wom);
                int reqBytes = bytePos + count;
                if (dst.Length < reqBytes)
                {
                    Array.Resize(ref dst, Math.Max(MsgConstants.InitialBufferSize, Math.Max(reqBytes + MsgConstants.BufferOverAllocateAmount, dst.Length * 2)));
                }
                span.CopyTo(dst.AsSpan(bytePos, count));
                WomSeekPos(wom) = endBits;
                if (endBits > WomLengthBits(wom)) { WomLengthBits(wom) = endBits; }
            }
            else
            {
                for (int i = 0; i < count; i++)
                {
                    msg.WriteByte(span[i]);
                }
            }
        }

        WbfDisposed(__instance) = true;
        WbfBuffer(__instance) = null;
        ReturnBitFieldList(buf);
        return false;
    }

    private static UnwrapSegmentReadMsgDelegate? BuildSegmentReadMsgUnwrapper(Type segType)
    {
        Type? openType = segmentReadMsgOpenType;
        if (openType == null || !segType.IsGenericType || segType.GetGenericTypeDefinition() != openType)
        {
            return null;
        }

        FieldInfo? fUnderlying = segType.GetField("underlyingMsg", AF);
        FieldInfo? fOffset = segType.GetField("offset", AF);
        if (fUnderlying == null || fOffset == null
            || fUnderlying.FieldType != typeof(IReadMessage)
            || fOffset.FieldType != typeof(int))
        {
            return null;
        }

        Type[] gargs = segType.GetGenericArguments();
        string suffix = gargs.Length > 0 ? gargs[0].Name : segType.Name;
        var dm = new DynamicMethod(
            "BaroTurbo_UnwrapSegMsg_" + suffix,
            typeof(IReadMessage),
            new[] { typeof(IReadMessage), typeof(int).MakeByRefType() },
            segType,
            skipVisibility: true);

        ILGenerator il = dm.GetILGenerator();
        LocalBuilder locSeg = il.DeclareLocal(segType);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Castclass, segType);
        il.Emit(OpCodes.Stloc, locSeg);

        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Ldloc, locSeg);
        il.Emit(OpCodes.Ldfld, fOffset);
        il.Emit(OpCodes.Stind_I4);

        il.Emit(OpCodes.Ldloc, locSeg);
        il.Emit(OpCodes.Ldfld, fUnderlying);
        il.Emit(OpCodes.Ret);

        return (UnwrapSegmentReadMsgDelegate)dm.CreateDelegate(typeof(UnwrapSegmentReadMsgDelegate));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryUnwrapSegmentReadMsg(IReadMessage inc, Type incType, out IReadMessage? underlying, out int offset)
    {
        SegmentUnwrapSlot? slot = lastSegMsgUnwrapSlot;
        if (slot != null && ReferenceEquals(slot.MsgType, incType))
        {
            underlying = slot.Unwrapper(inc, out offset);
            return underlying != null;
        }

        if (segmentReadMsgOpenType != null)
        {
            UnwrapSegmentReadMsgDelegate? unwrapper = segmentReadMsgUnwrappers.GetOrAdd(incType, BuildSegmentReadMsgUnwrapper);
            if (unwrapper != null)
            {
                lastSegMsgUnwrapSlot = new SegmentUnwrapSlot(incType, unwrapper);
                underlying = unwrapper(inc, out offset);
                return underlying != null;
            }
        }

        underlying = null;
        offset = 0;
        return false;
    }

    private static bool Pre_ReadOnlyBitField_Ctor(ReadOnlyBitField __instance, IReadMessage inc)
    {
        var setter = setRbfBuffer;
        var tables = singleByteBitFields;
        if (!canFastReadBitField || setter == null || tables == null) { return true; }

        FastBitFieldReads++;
        int startBitPos = inc.BitPosition;
        int lenBits = inc.LengthBits;
        if (startBitPos >= lenBits)
        {
            throw new MalformedDataException("Failed to find the end of the bit field: end of the message reached.");
        }

        // Fast direct-buffer scan when reading byte-aligned from concrete ReadOnlyMessage / ReadWriteMessage
        // or SegmentTableReader<T>.SegmentReadMsg wrapping one.
        Type incType = inc.GetType();
        if (startBitPos >= 0)
        {
            if ((startBitPos & 7) == 0 && (incType == readOnlyMsgType || incType == typeof(ReadWriteMessage)))
            {
                byte[] src = inc.Buffer;
                int bytePos = startBitPos >> 3;
                int maxBytes = Math.Min(src.Length, (lenBits + 7) >> 3);
                if (bytePos < maxBytes)
                {
                    byte fb0 = src[bytePos];
                    if ((fb0 & 0x80) != 0)
                    {
                        inc.BitPosition = startBitPos + 8;
                        setter(__instance, tables[fb0 & 0x7F]);
                        RbfIndex(__instance) = 0;
                        return false;
                    }

                    int scan = bytePos + 1;
                    while (scan < maxBytes && (scan << 3) < lenBits)
                    {
                        byte cur = src[scan++];
                        if ((cur & 0x80) != 0)
                        {
                            int cnt = scan - bytePos;
                            byte[] arr = new byte[cnt];
                            Buffer.BlockCopy(src, bytePos, arr, 0, cnt);
                            inc.BitPosition = startBitPos + cnt * 8;
                            setter(__instance, arr);
                            RbfIndex(__instance) = 0;
                            return false;
                        }
                    }
                    throw new MalformedDataException("Failed to find the end of the bit field: end of the message reached.");
                }
            }
            else
            {
                IReadMessage? underlying = null;
                int segOffset = 0;
#if CLIENT
                if (inc is PooledSegmentReadMsg pooledSeg && pooledSeg.UnderlyingMsg != null)
                {
                    underlying = pooledSeg.UnderlyingMsg;
                    segOffset = pooledSeg.Offset;
                }
                else
#endif
                {
                    TryUnwrapSegmentReadMsg(inc, incType, out underlying, out segOffset);
                }

                if (underlying != null)
                {
                    Type underlyingType = underlying.GetType();
                    int absStartBitPos = startBitPos + segOffset;
                    if (absStartBitPos >= 0
                        && (absStartBitPos & 7) == 0
                        && (underlyingType == readOnlyMsgType || underlyingType == typeof(ReadWriteMessage)))
                    {
                        byte[] src = underlying.Buffer;
                        int bytePos = absStartBitPos >> 3;
                        // SegmentReadMsg.Check() enforces newBitPos <= lengthBits after every ReadByte().
                        // Only take the direct fast path when the terminating byte fits strictly inside both
                        // underlying.Buffer and the segment's lengthBits; otherwise fall through to inc.ReadByte()
                        // so truncated/corrupt segments throw the exact vanilla exception type and message.
                        int maxSegBytes = (lenBits - startBitPos) >> 3;
                        int maxReadBytes = Math.Min(src.Length - bytePos, maxSegBytes);
                        if (maxReadBytes > 0)
                        {
                            byte fb0 = src[bytePos];
                            if ((fb0 & 0x80) != 0)
                            {
                                underlying.BitPosition = absStartBitPos + 8;
                                setter(__instance, tables[fb0 & 0x7F]);
                                RbfIndex(__instance) = 0;
                                FastSegmentBitFieldReads++;
                                return false;
                            }

                            int limit = bytePos + maxReadBytes;
                            int scan = bytePos + 1;
                            while (scan < limit)
                            {
                                byte cur = src[scan++];
                                if ((cur & 0x80) != 0)
                                {
                                    int cnt = scan - bytePos;
                                    byte[] arr = new byte[cnt];
                                    Buffer.BlockCopy(src, bytePos, arr, 0, cnt);
                                    underlying.BitPosition = absStartBitPos + cnt * 8;
                                    setter(__instance, arr);
                                    RbfIndex(__instance) = 0;
                                    FastSegmentBitFieldReads++;
                                    return false;
                                }
                            }
                        }
                    }
                }
            }
        }

        byte b0 = inc.ReadByte();
        if ((b0 & 0x80) != 0)
        {
            setter(__instance, tables[b0 & 0x7F]);
            RbfIndex(__instance) = 0;
            return false;
        }

        Span<byte> stackBuf = stackalloc byte[16];
        stackBuf[0] = b0;
        int count = 1;

        while (true)
        {
            if (inc.BitPosition >= inc.LengthBits)
            {
                throw new MalformedDataException("Failed to find the end of the bit field: end of the message reached.");
            }
            byte cur = inc.ReadByte();
            if (count < stackBuf.Length)
            {
                stackBuf[count++] = cur;
                if ((cur & 0x80) != 0)
                {
                    byte[] arr = new byte[count];
                    stackBuf.Slice(0, count).CopyTo(arr);
                    setter(__instance, arr);
                    RbfIndex(__instance) = 0;
                    return false;
                }
            }
            else
            {
                var overflow = new List<byte>(32);
                for (int i = 0; i < count; i++) { overflow.Add(stackBuf[i]); }
                overflow.Add(cur);
                while ((cur & 0x80) == 0)
                {
                    if (inc.BitPosition >= inc.LengthBits)
                    {
                        throw new MalformedDataException("Failed to find the end of the bit field: end of the message reached.");
                    }
                    cur = inc.ReadByte();
                    overflow.Add(cur);
                }
                setter(__instance, overflow.ToArray());
                RbfIndex(__instance) = 0;
                return false;
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool FastBitFieldReadBool(ReadOnlyBitField bf)
    {
        byte[] buf = getRbfBuffer!(bf);
        int idx = RbfIndex(bf);
        int byteIdx = idx / 7;
        int bitIdx = idx - byteIdx * 7;
        RbfIndex(bf) = idx + 1;
        return (buf[byteIdx] & (1u << bitIdx)) != 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static uint FastBitFieldReadBits(ReadOnlyBitField bf, int numberOfBits)
    {
        if (numberOfBits <= 0) { return 0u; }
        byte[] buf = getRbfBuffer!(bf);
        int idx = RbfIndex(bf);
        int byteIdx = idx / 7;
        int bitIdx = idx - byteIdx * 7;

        uint result = 0u;
        int shift = 0;
        int remaining = numberOfBits;
        while (remaining > 0)
        {
            int take = 7 - bitIdx;
            if (take > remaining) { take = remaining; }
            uint mask = (1u << take) - 1u;
            uint bits = ((uint)buf[byteIdx] >> bitIdx) & mask;
            result |= bits << shift;
            shift += take;
            remaining -= take;
            byteIdx++;
            bitIdx = 0;
        }

        RbfIndex(bf) = idx + numberOfBits;
        return result;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static float FastBitFieldReadFloat(ReadOnlyBitField bf, float min, float max, int numberOfBits)
    {
        int maxInt = (1 << numberOfBits) - 1;
        uint value = FastBitFieldReadBits(bf, numberOfBits);
        float range = max - min;
        return min + range * value / maxInt;
    }

    private static bool Pre_ReadOnlyBitField_ReadBoolean(ReadOnlyBitField __instance, ref bool __result)
    {
        if (!canFastReadBitField || getRbfBuffer == null) { return true; }
        __result = FastBitFieldReadBool(__instance);
        return false;
    }

    private static bool Pre_ReadOnlyBitField_ReadInteger(ReadOnlyBitField __instance, int min, int max, ref int __result)
    {
        if (!canFastReadBitField || getRbfBuffer == null) { return true; }
        uint range = (uint)(max - min);
        int numberOfBits = BitsToHoldUInt(range);
        __result = (int)(min + FastBitFieldReadBits(__instance, numberOfBits));
        return false;
    }

    private static bool Pre_ReadOnlyBitField_ReadFloat(ReadOnlyBitField __instance, float min, float max, int numberOfBits, ref float __result)
    {
        if (!canFastReadBitField || getRbfBuffer == null) { return true; }
        __result = FastBitFieldReadFloat(__instance, min, max, numberOfBits);
        return false;
    }

    private static bool Pre_WriteOnlyMessage_Ctor(WriteOnlyMessage __instance)
    {
        if (!canFastWomCtor) { return true; }
        WomBuf(__instance) = new byte[16];
        WomSeekPos(__instance) = 0;
        WomLengthBits(__instance) = 0;
        return false;
    }

    private static IEnumerable<CodeInstruction> Transpile_MsgWriter_EnsureBufferSize(
        IEnumerable<CodeInstruction> instructions)
    {
        MethodInfo? mathMax = typeof(Math).GetMethod(
            nameof(Math.Max),
            BindingFlags.Public | BindingFlags.Static,
            null,
            new[] { typeof(int), typeof(int) },
            null);
        MethodInfo? arrResizeOpen = typeof(Array).GetMethod(nameof(Array.Resize), BindingFlags.Public | BindingFlags.Static);
        MethodInfo? arrResizeByte = arrResizeOpen?.MakeGenericMethod(typeof(byte));
        if (mathMax == null || arrResizeByte == null)
        {
            ensureBufTranspilerApplied = false;
            return instructions;
        }

        var list = new List<CodeInstruction>(instructions);
        for (int i = 0; i + 1 < list.Count; i++)
        {
            if (list[i].opcode == OpCodes.Call && Equals(list[i].operand, mathMax)
                && list[i + 1].opcode == OpCodes.Call && Equals(list[i + 1].operand, arrResizeByte))
            {
                list.Insert(i + 1, new CodeInstruction(OpCodes.Ldc_I4, MsgConstants.InitialBufferSize));
                list.Insert(i + 2, new CodeInstruction(OpCodes.Call, mathMax));
                ensureBufTranspilerApplied = true;
                return list;
            }
        }

        ensureBufTranspilerApplied = false;
        return instructions;
    }

    public static Hull.NetworkFireSource[] AllocNetworkFireSources(int count)
        => count == 0 ? Array.Empty<Hull.NetworkFireSource>() : new Hull.NetworkFireSource[count];

    private static IEnumerable<CodeInstruction> Transpile_Hull_SharedStatusRead(
        IEnumerable<CodeInstruction> instructions)
    {
        MethodInfo? allocHelper = typeof(NetworkingOpt).GetMethod(
            nameof(AllocNetworkFireSources),
            BindingFlags.Public | BindingFlags.Static,
            null,
            new[] { typeof(int) },
            null);
        if (allocHelper == null)
        {
            hullStatusReadTranspilerApplied = false;
            return instructions;
        }

        var list = new List<CodeInstruction>(instructions);
        int replaced = 0;
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i].opcode == OpCodes.Newarr && Equals(list[i].operand, typeof(Hull.NetworkFireSource)))
            {
                list[i].opcode = OpCodes.Call;
                list[i].operand = allocHelper;
                replaced++;
            }
        }

        if (replaced == 1)
        {
            hullStatusReadTranspilerApplied = true;
            return list;
        }

        hullStatusReadTranspilerApplied = false;
        return instructions;
    }

    private static bool Pre_WriteOnlyMessage_PrepareForSending(
        WriteOnlyMessage __instance,
        bool compressPastThreshold,
        out bool isCompressed,
        out int length,
        ref byte[] __result)
    {
        isCompressed = false;
        length = 0;
        if (!canFastWomPrepare) { return true; }

        int lenBytes = __instance.LengthBytes;
        byte[] srcBuf = WomBuf(__instance);

        if (lenBytes <= MsgConstants.CompressionThreshold || !compressPastThreshold)
        {
            isCompressed = false;
            byte[] outBuf = lenBytes == 0 ? Array.Empty<byte>() : new byte[lenBytes];
            if (lenBytes > 0)
            {
                Buffer.BlockCopy(srcBuf, 0, outBuf, 0, lenBytes);
            }
            length = lenBytes;
            __result = outBuf;
            return false;
        }

        FastDeflateOps++;
        MemoryStream output = RentMemoryStream();
        try
        {
            using (var dstream = new DeflateStream(output, CompressionLevel.Fastest, leaveOpen: true))
            {
                dstream.Write(srcBuf, 0, lenBytes);
            }

            int compressedLen = (int)output.Length;
            if (compressedLen >= lenBytes)
            {
                isCompressed = false;
                byte[] outBuf = new byte[lenBytes];
                Buffer.BlockCopy(srcBuf, 0, outBuf, 0, lenBytes);
                length = lenBytes;
                __result = outBuf;
            }
            else
            {
                isCompressed = true;
                byte[] outBuf = new byte[compressedLen];
                Buffer.BlockCopy(output.GetBuffer(), 0, outBuf, 0, compressedLen);
                length = compressedLen;
                if (GameSettings.CurrentConfig.VerboseLogging)
                {
                    debugConsoleLog?.Invoke($"Compressed message: {lenBytes} to {compressedLen}");
                }
                __result = outBuf;
            }
        }
        finally
        {
            ReturnMemoryStream(output);
        }

        return false;
    }

    private static bool Pre_ReadOnlyMessage_Ctor(
        object __instance,
        byte[] inBuf,
        bool isCompressed,
        int startPos,
        int byteLength,
        NetworkConnection sender)
    {
        var init = initReadOnlyMsg;
        if (!canFastRomCtor || init == null || inBuf == null) { return true; }

        if (!isCompressed)
        {
            if (startPos < 0 || byteLength < 0 || startPos + byteLength > inBuf.Length)
            {
                return true;
            }

            FastReadOnlyMsgInits++;
            byte[] dst = byteLength == 0 ? Array.Empty<byte>() : new byte[byteLength];
            if (byteLength > 0)
            {
                Buffer.BlockCopy(inBuf, startPos, dst, 0, byteLength);
            }
            init(__instance, dst, byteLength * 8, sender, TimeSpan.Zero);
            return false;
        }

        if (startPos < 0 || byteLength < 0 || startPos + byteLength > inBuf.Length)
        {
            return true;
        }

        FastDeflateOps++;
        long decompressionStartTimestamp = Stopwatch.GetTimestamp();
        byte[] decompressedData;

        byte[] chunk = ArrayPool<byte>.Shared.Rent(MsgConstants.DecompressionChunkSize);
        MemoryStream output = RentMemoryStream();
        try
        {
            using (var input = new MemoryStream(inBuf, startPos, byteLength, writable: false))
            using (var dstream = new DeflateStream(input, CompressionMode.Decompress, leaveOpen: true))
            {
                while (true)
                {
                    int bytesRead;
                    try
                    {
                        bytesRead = dstream.Read(chunk, 0, MsgConstants.DecompressionChunkSize);
                    }
                    catch (InvalidDataException e)
                    {
                        throw new MalformedDataException(
                            "Failed to decompress the incoming message: the compressed data is malformed.", e);
                    }

                    if (bytesRead <= 0) { break; }

                    if (output.Length + bytesRead > MsgConstants.MaxDecompressedSize)
                    {
                        throw new MalformedDataException(
                            $"Failed to decompress the incoming message: the decompressed size exceeds the maximum allowed ({MsgConstants.MaxDecompressedSize} bytes). " +
                            "The message is malformed or a malicious \"decompression bomb\".");
                    }

                    output.Write(chunk, 0, bytesRead);
                }

                int totalLen = (int)output.Length;
                decompressedData = totalLen == 0 ? Array.Empty<byte>() : new byte[totalLen];
                if (totalLen > 0)
                {
                    Buffer.BlockCopy(output.GetBuffer(), 0, decompressedData, 0, totalLen);
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(chunk);
            ReturnMemoryStream(output);
        }

        TimeSpan elapsed = Stopwatch.GetElapsedTime(decompressionStartTimestamp);
        init(__instance, decompressedData, decompressedData.Length * 8, sender, elapsed);
        if (GameSettings.CurrentConfig.VerboseLogging)
        {
            debugConsoleLog?.Invoke($"Decompressing message: {byteLength} to {decompressedData.Length}");
        }
        return false;
    }

    private static bool Pre_MsgWriter_WriteDouble(ref byte[] buf, ref int bitPos, ref int bitLength, double val)
    {
        var wU64 = msgWriteUInt64;
        if (!canFastMsgWriteDouble || wU64 == null) { return true; }
        wU64(ref buf, ref bitPos, ref bitLength, BitConverter.DoubleToUInt64Bits(val));
        return false;
    }

    private static bool Pre_MsgWriter_WriteString(ref byte[] buf, ref int bitPos, ref int bitLength, string val)
    {
        var wVar = msgWriteVarUInt32;
        var ensure = msgEnsureBuf;
        var wBytes = msgWriteBytes;
        if (!canFastMsgWriteString || wVar == null || ensure == null || wBytes == null) { return true; }

        FastWriteStrings++;
        if (string.IsNullOrEmpty(val))
        {
            wVar(ref buf, ref bitPos, ref bitLength, 0u);
            return false;
        }

        int byteCount = Encoding.UTF8.GetByteCount(val);
        wVar(ref buf, ref bitPos, ref bitLength, (uint)byteCount);

        if ((bitPos & 7) == 0)
        {
            int endBits = bitPos + byteCount * 8;
            ensure(ref buf, endBits);
            Encoding.UTF8.GetBytes(val.AsSpan(), buf.AsSpan(bitPos >> 3, byteCount));
            bitPos = endBits;
            if (bitPos > bitLength) { bitLength = bitPos; }
            return false;
        }

        byte[] tmp = ArrayPool<byte>.Shared.Rent(byteCount);
        try
        {
            Encoding.UTF8.GetBytes(val.AsSpan(), tmp.AsSpan(0, byteCount));
            wBytes(ref buf, ref bitPos, ref bitLength, tmp, 0, byteCount);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(tmp);
        }
        return false;
    }

    private static bool Pre_MsgReader_ReadSingle(byte[] buf, ref int bitPos, ref float __result)
    {
        if (!canFastMsgReadSingle || msgReadUInt32 == null) { return true; }
        if ((bitPos & 7) == 0)
        {
            if (bitPos < 0 || bitPos + 32L > (long)buf.Length * 8)
            {
                throw new MalformedDataException($"Tried to read 32 bits at bit position {bitPos}, but the buffer is only {buf.Length} bytes long.");
            }
            __result = BitConverter.ToSingle(buf, bitPos >> 3);
            bitPos += 32;
            return false;
        }

        uint bits = msgReadUInt32(buf, ref bitPos);
        __result = BitConverter.UInt32BitsToSingle(bits);
        return false;
    }

    private static bool Pre_MsgReader_ReadDouble(byte[] buf, ref int bitPos, ref double __result)
    {
        if (!canFastMsgReadDouble || msgReadUInt64 == null) { return true; }
        if ((bitPos & 7) == 0)
        {
            if (bitPos < 0 || bitPos + 64L > (long)buf.Length * 8)
            {
                throw new MalformedDataException($"Tried to read 64 bits at bit position {bitPos}, but the buffer is only {buf.Length} bytes long.");
            }
            __result = BitConverter.ToDouble(buf, bitPos >> 3);
            bitPos += 64;
            return false;
        }

        ulong bits = msgReadUInt64(buf, ref bitPos);
        __result = BitConverter.UInt64BitsToDouble(bits);
        return false;
    }

    private static bool Pre_MsgReader_ReadString(byte[] buf, ref int bitPos, ref string? __result)
    {
        var rVar = msgReadVarUInt32;
        var nbRead = netBitReadBytes;
        if (!canFastMsgReadString || rVar == null || nbRead == null) { return true; }

        int bitLength = buf.Length * 8;
        int byteLen = (int)rVar(buf, ref bitPos);
        if (byteLen <= 0)
        {
            __result = string.Empty;
            return false;
        }

        if ((ulong)(bitLength - bitPos) < (ulong)byteLen * 8UL)
        {
            __result = null;
            return false;
        }

        if ((bitPos & 7) == 0)
        {
            __result = Encoding.UTF8.GetString(buf, bitPos >> 3, byteLen);
            bitPos += 8 * byteLen;
            return false;
        }

        byte[] tmp = ArrayPool<byte>.Shared.Rent(byteLen);
        try
        {
            nbRead(buf, byteLen, bitPos, tmp, 0);
            bitPos += 8 * byteLen;
            __result = Encoding.UTF8.GetString(tmp, 0, byteLen);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(tmp);
        }
        return false;
    }

    private static bool Pre_GetPropertiesAndFields(Type type)
    {
        if (!canFastNetStruct || storeCachedVar == null || type == null) { return true; }
        if (ReferenceEquals(type, lastCompiledType) || compiledTypes.ContainsKey(type)) { return true; }

        lock (compileLock)
        {
            if (compiledTypes.ContainsKey(type)) { return true; }
            TryCompileAndCacheStruct(type);
        }

        return true;
    }

    private static void Post_PurgeCache()
    {
        lock (compileLock)
        {
            lastCompiledType = null;
            compiledTypes.Clear();
            nestedWriters.Clear();
            nestedReaders.Clear();
        }
    }

    private static object? IdentityGet(object? obj) => obj;

    private static object? CaptureReadArgs(IReadMessage inc, NetworkSerialize attr, ReadOnlyBitField bitField)
    {
        pendingReadMsg = inc;
        pendingReadBitField = bitField;
        return null;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static IReadMessage TakePendingReadArgs(out ReadOnlyBitField bitField)
    {
        IReadMessage? inc = pendingReadMsg;
        ReadOnlyBitField? bf = pendingReadBitField;
        pendingReadMsg = null;
        pendingReadBitField = null;
        if (inc == null || bf == null)
        {
            throw new InvalidOperationException("NetworkingOpt: missing pending read context.");
        }
        bitField = bf;
        return inc;
    }

    internal static void ThrowNullArg(string paramName) => throw new ArgumentNullException(paramName);

    internal static void ThrowInvalidEnum(int enumNameIdx, int value)
    {
        string name = (uint)enumNameIdx < (uint)enumTypeNames.Count ? enumTypeNames[enumNameIdx] : "Enum";
        throw new InvalidOperationException($"An enum {name} with value {value} could not be found in ReadEnum");
    }

    internal static void ValidateSparseEnum(int setIndex, int enumNameIdx, int value)
    {
        if (!sparseEnumValidSets[setIndex].Contains(value))
        {
            ThrowInvalidEnum(enumNameIdx, value);
        }
    }

    internal static AccountId ReadAccountIdHelper(IReadMessage inc)
    {
        string str = inc.ReadString();
        return AccountId.Parse(str).TryUnwrap(out AccountId? accountId)
            ? accountId
            : throw new InvalidCastException($"Could not parse \"{str}\" as an {nameof(AccountId)}");
    }

    internal static void WriteAccountIdHelper(IWriteMessage msg, AccountId accountId)
    {
        msg.WriteString(accountId.StringRepresentation);
    }

    private static readonly long MinDateTimeTicks = DateTime.MinValue.Ticks;
    private static readonly long MaxDateTimeTicks = DateTime.MaxValue.Ticks;
    private static readonly short MinTzMinutes = (short)TimeSpan.FromHours(-12).TotalMinutes;
    private static readonly short MaxTzMinutes = (short)TimeSpan.FromHours(14).TotalMinutes;

    internal static SerializableDateTime ReadSerializableDateTimeHelper(IReadMessage inc)
    {
        long ticks = inc.ReadInt64();
        short timezone = inc.ReadInt16();
        if (ticks < MinDateTimeTicks || ticks > MaxDateTimeTicks)
        {
            throw new Exception($"Incoming SerializableDateTime ticks out of range (ticks: {ticks}, timezone: {timezone})");
        }
        if (timezone < MinTzMinutes || timezone > MaxTzMinutes)
        {
            throw new Exception($"Incoming SerializableDateTime timezone out of range (ticks: {ticks}, timezone: {timezone})");
        }
        return new SerializableDateTime(new DateTime(ticks), new SerializableTimeZone(TimeSpan.FromMinutes(timezone)));
    }

    internal static void WriteSerializableDateTimeHelper(IWriteMessage msg, SerializableDateTime dateTime)
    {
        msg.WriteInt64(dateTime.Ticks);
        msg.WriteInt16((short)(dateTime.TimeZone.Value.Ticks / TimeSpan.TicksPerMinute));
    }

    internal static void InvokeNestedWriter(Type nestedType, object val, IWriteMessage msg, WriteOnlyBitField bitField)
    {
        if (nestedWriters.TryGetValue(nestedType, out StructWriteHelperDelegate? del))
        {
            del(val, msg, bitField);
            return;
        }
        throw new InvalidOperationException($"Missing compiled nested writer for {nestedType}");
    }

    internal static object InvokeNestedReader(Type nestedType, IReadMessage inc, ReadOnlyBitField bitField)
    {
        object obj = Activator.CreateInstance(nestedType)
            ?? throw new InvalidOperationException($"Failed to instantiate {nestedType}");
        if (nestedReaders.TryGetValue(nestedType, out StructReadHelperDelegate? del))
        {
            del(obj, inc, bitField);
            return obj;
        }
        throw new InvalidOperationException($"Missing compiled nested reader for {nestedType}");
    }

    private readonly struct MemberPlan
    {
        public readonly MemberInfo Member;
        public readonly Type MemberType;
        public readonly NetworkSerialize Attribute;
        public readonly bool HasOwnAttribute;

        public MemberPlan(MemberInfo member, Type memberType, NetworkSerialize attribute, bool hasOwnAttribute)
        {
            Member = member;
            MemberType = memberType;
            Attribute = attribute;
            HasOwnAttribute = hasOwnAttribute;
        }
    }

    private static List<MemberPlan>? DiscoverMembers(Type type)
    {
        NetworkSerialize? typeAttr = type.GetCustomAttribute<NetworkSerialize>();
        var list = new List<MemberPlan>();

        PropertyInfo[] props = type.GetProperties();
        for (int i = 0; i < props.Length; i++)
        {
            PropertyInfo pi = props[i];
            NetworkSerialize? ownAttr = pi.GetCustomAttribute<NetworkSerialize>();
            NetworkSerialize? effAttr = ownAttr ?? typeAttr;
            if (effAttr == null) { continue; }
            MethodInfo? getM = pi.GetGetMethod();
            if (getM == null || getM.IsStatic) { continue; }
            if (pi.SetMethod == null) { continue; }
            list.Add(new MemberPlan(pi, pi.PropertyType, effAttr, ownAttr != null));
        }

        FieldInfo[] fields = type.GetFields();
        for (int i = 0; i < fields.Length; i++)
        {
            FieldInfo fi = fields[i];
            NetworkSerialize? ownAttr = fi.GetCustomAttribute<NetworkSerialize>();
            NetworkSerialize? effAttr = ownAttr ?? typeAttr;
            if (effAttr == null) { continue; }
            if (fi.IsStatic) { continue; }
            list.Add(new MemberPlan(fi, fi.FieldType, effAttr, ownAttr != null));
        }

        if (list.Count == 0) { return list; }

        bool allOwn = true;
        for (int i = 0; i < list.Count; i++)
        {
            if (!list[i].HasOwnAttribute) { allOwn = false; break; }
        }

        if (allOwn)
        {
            // Stable sort by OrderKey (matches Enumerable.OrderBy in vanilla)
            list = list.OrderBy(static m => m.Attribute.OrderKey).ToList();
        }

        return list;
    }

    private static bool IsSupportedType(Type t, HashSet<Type> visited)
    {
        if (t == typeof(bool) || t == typeof(byte) || t == typeof(ushort) || t == typeof(short)
            || t == typeof(uint) || t == typeof(int) || t == typeof(ulong) || t == typeof(long)
            || t == typeof(float) || t == typeof(double) || t == typeof(string)
            || t == typeof(Identifier) || t == typeof(AccountId) || t == typeof(Color)
            || t == typeof(Vector2) || t == typeof(SerializableDateTime) || t == typeof(NetLimitedString))
        {
            return true;
        }

        if (t.IsEnum)
        {
            Type ut = Enum.GetUnderlyingType(t);
            return (ut == typeof(int) || ut == typeof(byte) || ut == typeof(sbyte) || ut == typeof(short) || ut == typeof(ushort))
                && Enum.GetValues(t).Length > 0;
        }

        if (t.IsArray)
        {
            if (t.GetArrayRank() != 1) { return false; }
            return IsSupportedType(t.GetElementType()!, visited);
        }

        if (Nullable.GetUnderlyingType(t) is Type nt)
        {
            return IsSupportedType(nt, visited);
        }

        if (t.IsGenericType)
        {
            Type gdef = t.GetGenericTypeDefinition();
            if (gdef == typeof(Option<>))
            {
                return IsSupportedType(t.GetGenericArguments()[0], visited);
            }
            if (immArrayGenericType != null && gdef == immArrayGenericType && immAsArrayOpen != null && immAsImmutableOpen != null)
            {
                return IsSupportedType(t.GetGenericArguments()[0], visited);
            }
        }

        if (typeof(INetSerializableStruct).IsAssignableFrom(t) && !t.IsInterface && !t.IsAbstract)
        {
            if (!t.IsValueType && t.GetConstructor(AF, null, Type.EmptyTypes, null) == null)
            {
                return false;
            }
            if (!visited.Add(t)) { return true; }
            List<MemberPlan>? members = DiscoverMembers(t);
            if (members == null) { return false; }
            for (int i = 0; i < members.Count; i++)
            {
                if (!IsSupportedType(members[i].MemberType, visited)) { return false; }
            }
            return true;
        }

        return false;
    }

    private static void TryCompileAndCacheStruct(Type type)
    {
        if (nspType == null || cachedVarType == null || rwBehaviorGenericType == null
            || rwReadDelGenericType == null || rwWriteDelGenericType == null || storeCachedVar == null)
        {
            compiledTypes[type] = false;
            return;
        }

        try
        {
            List<MemberPlan>? members = DiscoverMembers(type);
            if (members == null || members.Count == 0)
            {
                compiledTypes[type] = false;
                return;
            }

            var visited = new HashSet<Type> { type };
            for (int i = 0; i < members.Count; i++)
            {
                if (!IsSupportedType(members[i].MemberType, visited))
                {
                    compiledTypes[type] = false;
                    return;
                }
            }

            Type behaviorObjType = rwBehaviorGenericType.MakeGenericType(typeof(object));
            Type readDelType = rwReadDelGenericType.MakeGenericType(typeof(object));
            Type writeDelType = rwWriteDelGenericType.MakeGenericType(typeof(object));
            ConstructorInfo? behaviorCtor = behaviorObjType.GetConstructor(new[] { readDelType, writeDelType });
            if (behaviorCtor == null)
            {
                compiledTypes[type] = false;
                return;
            }

            var writeDm = new DynamicMethod(
                "BaroTurbo_Write_" + type.Name,
                typeof(void),
                new[] { typeof(object), typeof(NetworkSerialize), typeof(IWriteMessage), typeof(WriteOnlyBitField) },
                nspType,
                skipVisibility: true);
            {
                ILGenerator il = writeDm.GetILGenerator();
                LocalBuilder instLoc = EmitUnpackTargetForWrite(il, type, argIndex: 0);
                var activeStack = new HashSet<Type> { type };
                EmitWriteMembers(il, type, members, instLoc, isByRef: type.IsValueType, msgArg: 2, bfArg: 3, activeStack, depth: 0);
                il.Emit(OpCodes.Ret);
            }
            Delegate writeDel = writeDm.CreateDelegate(writeDelType);

            MethodInfo mCapture = typeof(NetworkingOpt).GetMethod(nameof(CaptureReadArgs), AF)!;
            Delegate readDel = Delegate.CreateDelegate(readDelType, mCapture);

            object behavior = behaviorCtor.Invoke(new object[] { readDel, writeDel });

            Type? getDelType = cachedVarType.GetNestedType("GetValueDelegate", AF);
            Type? setDelType = cachedVarType.GetNestedType("SetValueDelegate", AF);
            if (getDelType == null || setDelType == null)
            {
                compiledTypes[type] = false;
                return;
            }

            var setDm = new DynamicMethod(
                "BaroTurbo_ReadInto_" + type.Name,
                typeof(void),
                new[] { typeof(object), typeof(object) },
                nspType,
                skipVisibility: true);
            {
                ILGenerator il = setDm.GetILGenerator();
                LocalBuilder locBf = il.DeclareLocal(typeof(ReadOnlyBitField));
                LocalBuilder locInc = il.DeclareLocal(typeof(IReadMessage));
                il.Emit(OpCodes.Ldloca, locBf);
                il.Emit(OpCodes.Call, typeof(NetworkingOpt).GetMethod(nameof(TakePendingReadArgs), AF)!);
                il.Emit(OpCodes.Stloc, locInc);

                LocalBuilder instLoc = EmitUnpackTargetForWrite(il, type, argIndex: 0);
                var activeStack = new HashSet<Type> { type };
                EmitReadMembers(il, type, members, instLoc, isByRef: type.IsValueType, locInc, locBf, activeStack, depth: 0);
                il.Emit(OpCodes.Ret);
            }

            Delegate setDel = setDm.CreateDelegate(setDelType);
            Delegate getDel = Delegate.CreateDelegate(getDelType, typeof(NetworkingOpt).GetMethod(nameof(IdentityGet), AF)!);

            object cachedVar = BuildCachedReflectedVariable(cachedVarType, type, behavior, members[0].Attribute, getDel, setDel);

            storeCachedVar(type, cachedVar);
            compiledTypes[type] = true;
            lastCompiledType = type;
            Interlocked.Increment(ref CompiledStructTypes);
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.LogWarning($"NetworkingOpt compile fallback for {type.FullName}: {ex.Message}");
            compiledTypes[type] = false;
        }
    }

    private static object BuildCachedReflectedVariable(
        Type cachedVarT,
        Type structType,
        object behavior,
        NetworkSerialize attr,
        Delegate getDel,
        Delegate setDel)
    {
        object boxed = Activator.CreateInstance(cachedVarT)!;
        cachedVarT.GetField("Name", AF)!.SetValue(boxed, structType.Name);
        cachedVarT.GetField("Type", AF)!.SetValue(boxed, structType);
        cachedVarT.GetField("Behavior", AF)!.SetValue(boxed, behavior);
        cachedVarT.GetField("Attribute", AF)!.SetValue(boxed, attr);
        cachedVarT.GetField("GetValue", AF)!.SetValue(boxed, getDel);
        cachedVarT.GetField("SetValue", AF)!.SetValue(boxed, setDel);
        cachedVarT.GetField("HasOwnAttribute", AF)!.SetValue(boxed, true);
        return boxed;
    }

    private static void EnsureNestedHelpers(Type nestedType)
    {
        if (nestedWriters.ContainsKey(nestedType) && nestedReaders.ContainsKey(nestedType)) { return; }
        List<MemberPlan>? members = DiscoverMembers(nestedType);
        if (members == null) { return; }

        if (!nestedWriters.ContainsKey(nestedType))
        {
            var wDm = new DynamicMethod(
                "BaroTurbo_NestedWrite_" + nestedType.Name,
                typeof(void),
                new[] { typeof(object), typeof(IWriteMessage), typeof(WriteOnlyBitField) },
                nspType!,
                skipVisibility: true);
            ILGenerator il = wDm.GetILGenerator();
            LocalBuilder instLoc = EmitUnpackTargetForWrite(il, nestedType, argIndex: 0);
            var stack = new HashSet<Type> { nestedType };
            EmitWriteMembers(il, nestedType, members, instLoc, isByRef: nestedType.IsValueType, msgArg: 1, bfArg: 2, stack, depth: 0);
            il.Emit(OpCodes.Ret);
            nestedWriters[nestedType] = (StructWriteHelperDelegate)wDm.CreateDelegate(typeof(StructWriteHelperDelegate));
        }

        if (!nestedReaders.ContainsKey(nestedType))
        {
            var rDm = new DynamicMethod(
                "BaroTurbo_NestedRead_" + nestedType.Name,
                typeof(void),
                new[] { typeof(object), typeof(IReadMessage), typeof(ReadOnlyBitField) },
                nspType!,
                skipVisibility: true);
            ILGenerator il = rDm.GetILGenerator();
            LocalBuilder locInc = il.DeclareLocal(typeof(IReadMessage));
            LocalBuilder locBf = il.DeclareLocal(typeof(ReadOnlyBitField));
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Stloc, locInc);
            il.Emit(OpCodes.Ldarg_2);
            il.Emit(OpCodes.Stloc, locBf);
            LocalBuilder instLoc = EmitUnpackTargetForWrite(il, nestedType, argIndex: 0);
            var stack = new HashSet<Type> { nestedType };
            EmitReadMembers(il, nestedType, members, instLoc, isByRef: nestedType.IsValueType, locInc, locBf, stack, depth: 0);
            il.Emit(OpCodes.Ret);
            nestedReaders[nestedType] = (StructReadHelperDelegate)rDm.CreateDelegate(typeof(StructReadHelperDelegate));
        }
    }

    private static LocalBuilder EmitUnpackTargetForWrite(ILGenerator il, Type type, int argIndex)
    {
        if (type.IsValueType)
        {
            LocalBuilder ptrLoc = il.DeclareLocal(type.MakeByRefType());
            EmitLdarg(il, argIndex);
            il.Emit(OpCodes.Unbox, type);
            il.Emit(OpCodes.Stloc, ptrLoc);
            return ptrLoc;
        }
        else
        {
            LocalBuilder refLoc = il.DeclareLocal(type);
            EmitLdarg(il, argIndex);
            il.Emit(OpCodes.Castclass, type);
            il.Emit(OpCodes.Stloc, refLoc);
            return refLoc;
        }
    }

    private static void EmitLdarg(ILGenerator il, int idx)
    {
        switch (idx)
        {
            case 0: il.Emit(OpCodes.Ldarg_0); break;
            case 1: il.Emit(OpCodes.Ldarg_1); break;
            case 2: il.Emit(OpCodes.Ldarg_2); break;
            case 3: il.Emit(OpCodes.Ldarg_3); break;
            default: il.Emit(OpCodes.Ldarg_S, (byte)idx); break;
        }
    }

    private static readonly MethodInfo MWriteByte = typeof(IWriteMessage).GetMethod(nameof(IWriteMessage.WriteByte))!;
    private static readonly MethodInfo MWriteUInt16 = typeof(IWriteMessage).GetMethod(nameof(IWriteMessage.WriteUInt16))!;
    private static readonly MethodInfo MWriteInt16 = typeof(IWriteMessage).GetMethod(nameof(IWriteMessage.WriteInt16))!;
    private static readonly MethodInfo MWriteUInt32 = typeof(IWriteMessage).GetMethod(nameof(IWriteMessage.WriteUInt32))!;
    private static readonly MethodInfo MWriteInt32 = typeof(IWriteMessage).GetMethod(nameof(IWriteMessage.WriteInt32))!;
    private static readonly MethodInfo MWriteUInt64 = typeof(IWriteMessage).GetMethod(nameof(IWriteMessage.WriteUInt64))!;
    private static readonly MethodInfo MWriteInt64 = typeof(IWriteMessage).GetMethod(nameof(IWriteMessage.WriteInt64))!;
    private static readonly MethodInfo MWriteSingle = typeof(IWriteMessage).GetMethod(nameof(IWriteMessage.WriteSingle))!;
    private static readonly MethodInfo MWriteDouble = typeof(IWriteMessage).GetMethod(nameof(IWriteMessage.WriteDouble))!;
    private static readonly MethodInfo MWriteString = typeof(IWriteMessage).GetMethod(nameof(IWriteMessage.WriteString))!;
    private static readonly MethodInfo MWriteIdentifier = typeof(IWriteMessage).GetMethod(nameof(IWriteMessage.WriteIdentifier))!;
    private static readonly MethodInfo MWriteColorRgb = typeof(IWriteMessage).GetMethod(nameof(IWriteMessage.WriteColorR8G8B8))!;
    private static readonly MethodInfo MWriteColorRgba = typeof(IWriteMessage).GetMethod(nameof(IWriteMessage.WriteColorR8G8B8A8))!;
    private static readonly MethodInfo MWriteBytes = typeof(IWriteMessage).GetMethod(nameof(IWriteMessage.WriteBytes))!;

    private static readonly MethodInfo MReadByte = typeof(IReadMessage).GetMethod(nameof(IReadMessage.ReadByte))!;
    private static readonly MethodInfo MReadUInt16 = typeof(IReadMessage).GetMethod(nameof(IReadMessage.ReadUInt16))!;
    private static readonly MethodInfo MReadInt16 = typeof(IReadMessage).GetMethod(nameof(IReadMessage.ReadInt16))!;
    private static readonly MethodInfo MReadUInt32 = typeof(IReadMessage).GetMethod(nameof(IReadMessage.ReadUInt32))!;
    private static readonly MethodInfo MReadInt32 = typeof(IReadMessage).GetMethod(nameof(IReadMessage.ReadInt32))!;
    private static readonly MethodInfo MReadUInt64 = typeof(IReadMessage).GetMethod(nameof(IReadMessage.ReadUInt64))!;
    private static readonly MethodInfo MReadInt64 = typeof(IReadMessage).GetMethod(nameof(IReadMessage.ReadInt64))!;
    private static readonly MethodInfo MReadSingle = typeof(IReadMessage).GetMethod(nameof(IReadMessage.ReadSingle))!;
    private static readonly MethodInfo MReadDouble = typeof(IReadMessage).GetMethod(nameof(IReadMessage.ReadDouble))!;
    private static readonly MethodInfo MReadString = typeof(IReadMessage).GetMethod(nameof(IReadMessage.ReadString))!;
    private static readonly MethodInfo MReadIdentifier = typeof(IReadMessage).GetMethod(nameof(IReadMessage.ReadIdentifier))!;
    private static readonly MethodInfo MReadColorRgb = typeof(IReadMessage).GetMethod(nameof(IReadMessage.ReadColorR8G8B8))!;
    private static readonly MethodInfo MReadColorRgba = typeof(IReadMessage).GetMethod(nameof(IReadMessage.ReadColorR8G8B8A8))!;
    private static readonly MethodInfo MReadBytes = typeof(IReadMessage).GetMethod(nameof(IReadMessage.ReadBytes))!;

    private static readonly MethodInfo MFastBfWriteBool = typeof(NetworkingOpt).GetMethod(nameof(FastBitFieldWriteBool), AF)!;
    private static readonly MethodInfo MFastBfWriteBits = typeof(NetworkingOpt).GetMethod(nameof(FastBitFieldWriteBits), AF)!;
    private static readonly MethodInfo MFastBfWriteFloat = typeof(NetworkingOpt).GetMethod(nameof(FastBitFieldWriteFloat), AF)!;
    private static readonly MethodInfo MFastBfReadBool = typeof(NetworkingOpt).GetMethod(nameof(FastBitFieldReadBool), AF)!;
    private static readonly MethodInfo MFastBfReadBits = typeof(NetworkingOpt).GetMethod(nameof(FastBitFieldReadBits), AF)!;
    private static readonly MethodInfo MFastBfReadFloat = typeof(NetworkingOpt).GetMethod(nameof(FastBitFieldReadFloat), AF)!;

    private static readonly MethodInfo MThrowNullArg = typeof(NetworkingOpt).GetMethod(nameof(ThrowNullArg), AF)!;
    private static readonly MethodInfo MThrowInvalidEnum = typeof(NetworkingOpt).GetMethod(nameof(ThrowInvalidEnum), AF)!;
    private static readonly MethodInfo MValidateSparseEnum = typeof(NetworkingOpt).GetMethod(nameof(ValidateSparseEnum), AF)!;
    private static readonly MethodInfo MReadAccountId = typeof(NetworkingOpt).GetMethod(nameof(ReadAccountIdHelper), AF)!;
    private static readonly MethodInfo MWriteAccountId = typeof(NetworkingOpt).GetMethod(nameof(WriteAccountIdHelper), AF)!;
    private static readonly MethodInfo MReadDateTime = typeof(NetworkingOpt).GetMethod(nameof(ReadSerializableDateTimeHelper), AF)!;
    private static readonly MethodInfo MWriteDateTime = typeof(NetworkingOpt).GetMethod(nameof(WriteSerializableDateTimeHelper), AF)!;
    private static readonly MethodInfo MInvokeNestedWriter = typeof(NetworkingOpt).GetMethod(nameof(InvokeNestedWriter), AF)!;
    private static readonly MethodInfo MInvokeNestedReader = typeof(NetworkingOpt).GetMethod(nameof(InvokeNestedReader), AF)!;

    private static readonly FieldInfo FVec2X = typeof(Vector2).GetField(nameof(Vector2.X))!;
    private static readonly FieldInfo FVec2Y = typeof(Vector2).GetField(nameof(Vector2.Y))!;
    private static readonly ConstructorInfo CVec2 = typeof(Vector2).GetConstructor(new[] { typeof(float), typeof(float) })!;
    private static readonly PropertyInfo PNetLimitedValue = typeof(NetLimitedString).GetProperty(nameof(NetLimitedString.Value))!;
    private static readonly ConstructorInfo CNetLimited = typeof(NetLimitedString).GetConstructor(new[] { typeof(string) })!;

    private static void EmitWriteMembers(
        ILGenerator il,
        Type ownerType,
        List<MemberPlan> members,
        LocalBuilder ownerLoc,
        bool isByRef,
        int msgArg,
        int bfArg,
        HashSet<Type> activeStack,
        int depth)
    {
        for (int i = 0; i < members.Count; i++)
        {
            MemberPlan m = members[i];
            LocalBuilder valLoc = il.DeclareLocal(m.MemberType);

            il.Emit(OpCodes.Ldloc, ownerLoc);
            if (m.Member is FieldInfo fi)
            {
                il.Emit(OpCodes.Ldfld, fi);
            }
            else
            {
                PropertyInfo pi = (PropertyInfo)m.Member;
                MethodInfo getter = pi.GetMethod!;
                il.Emit(isByRef ? OpCodes.Call : OpCodes.Callvirt, getter);
            }
            il.Emit(OpCodes.Stloc, valLoc);

            EmitWriteValue(il, m.MemberType, valLoc, m.Attribute, msgArg, bfArg, activeStack, depth);
        }
    }

    private static void EmitWriteValue(
        ILGenerator il,
        Type t,
        LocalBuilder valLoc,
        NetworkSerialize attr,
        int msgArg,
        int bfArg,
        HashSet<Type> activeStack,
        int depth)
    {
        if (t == typeof(bool))
        {
            EmitLdarg(il, bfArg);
            il.Emit(OpCodes.Ldloc, valLoc);
            il.Emit(OpCodes.Call, MFastBfWriteBool);
            return;
        }
        if (t == typeof(byte))
        {
            EmitLdarg(il, msgArg);
            il.Emit(OpCodes.Ldloc, valLoc);
            il.Emit(OpCodes.Callvirt, MWriteByte);
            return;
        }
        if (t == typeof(ushort))
        {
            EmitLdarg(il, msgArg);
            il.Emit(OpCodes.Ldloc, valLoc);
            il.Emit(OpCodes.Callvirt, MWriteUInt16);
            return;
        }
        if (t == typeof(short))
        {
            EmitLdarg(il, msgArg);
            il.Emit(OpCodes.Ldloc, valLoc);
            il.Emit(OpCodes.Callvirt, MWriteInt16);
            return;
        }
        if (t == typeof(uint))
        {
            EmitLdarg(il, msgArg);
            il.Emit(OpCodes.Ldloc, valLoc);
            il.Emit(OpCodes.Callvirt, MWriteUInt32);
            return;
        }
        if (t == typeof(int))
        {
            if (attr.MinValueInt > int.MinValue || attr.MaxValueInt < int.MaxValue)
            {
                uint range = (uint)(attr.MaxValueInt - attr.MinValueInt);
                int bits = BitsToHoldUInt(range);
                EmitLdarg(il, bfArg);
                il.Emit(OpCodes.Ldloc, valLoc);
                if (attr.MinValueInt != 0)
                {
                    il.Emit(OpCodes.Ldc_I4, attr.MinValueInt);
                    il.Emit(OpCodes.Sub);
                }
                il.Emit(OpCodes.Ldc_I4, bits);
                il.Emit(OpCodes.Call, MFastBfWriteBits);
            }
            else
            {
                EmitLdarg(il, msgArg);
                il.Emit(OpCodes.Ldloc, valLoc);
                il.Emit(OpCodes.Callvirt, MWriteInt32);
            }
            return;
        }
        if (t == typeof(ulong))
        {
            EmitLdarg(il, msgArg);
            il.Emit(OpCodes.Ldloc, valLoc);
            il.Emit(OpCodes.Callvirt, MWriteUInt64);
            return;
        }
        if (t == typeof(long))
        {
            EmitLdarg(il, msgArg);
            il.Emit(OpCodes.Ldloc, valLoc);
            il.Emit(OpCodes.Callvirt, MWriteInt64);
            return;
        }
        if (t == typeof(float))
        {
            EmitWriteSingleValue(il, valLoc, attr, msgArg, bfArg);
            return;
        }
        if (t == typeof(double))
        {
            EmitLdarg(il, msgArg);
            il.Emit(OpCodes.Ldloc, valLoc);
            il.Emit(OpCodes.Callvirt, MWriteDouble);
            return;
        }
        if (t == typeof(string))
        {
            EmitLdarg(il, msgArg);
            il.Emit(OpCodes.Ldloc, valLoc);
            il.Emit(OpCodes.Callvirt, MWriteString);
            return;
        }
        if (t == typeof(NetLimitedString))
        {
            EmitLdarg(il, msgArg);
            il.Emit(OpCodes.Ldloca, valLoc);
            il.Emit(OpCodes.Call, PNetLimitedValue.GetMethod!);
            il.Emit(OpCodes.Callvirt, MWriteString);
            return;
        }
        if (t == typeof(Identifier))
        {
            EmitLdarg(il, msgArg);
            il.Emit(OpCodes.Ldloc, valLoc);
            il.Emit(OpCodes.Callvirt, MWriteIdentifier);
            return;
        }
        if (t == typeof(AccountId))
        {
            EmitLdarg(il, msgArg);
            il.Emit(OpCodes.Ldloc, valLoc);
            il.Emit(OpCodes.Call, MWriteAccountId);
            return;
        }
        if (t == typeof(Color))
        {
            EmitLdarg(il, msgArg);
            il.Emit(OpCodes.Ldloc, valLoc);
            il.Emit(OpCodes.Callvirt, attr.IncludeColorAlpha ? MWriteColorRgba : MWriteColorRgb);
            return;
        }
        if (t == typeof(Vector2))
        {
            LocalBuilder locF = il.DeclareLocal(typeof(float));
            il.Emit(OpCodes.Ldloca, valLoc);
            il.Emit(OpCodes.Ldfld, FVec2X);
            il.Emit(OpCodes.Stloc, locF);
            EmitWriteSingleValue(il, locF, attr, msgArg, bfArg);

            il.Emit(OpCodes.Ldloca, valLoc);
            il.Emit(OpCodes.Ldfld, FVec2Y);
            il.Emit(OpCodes.Stloc, locF);
            EmitWriteSingleValue(il, locF, attr, msgArg, bfArg);
            return;
        }
        if (t == typeof(SerializableDateTime))
        {
            EmitLdarg(il, msgArg);
            il.Emit(OpCodes.Ldloc, valLoc);
            il.Emit(OpCodes.Call, MWriteDateTime);
            return;
        }
        if (t.IsEnum)
        {
            GetEnumMeta(t, out int min, out int max, out _, out _, out _);
            int bits = BitsToHoldUInt((uint)(max - min));
            EmitLdarg(il, bfArg);
            il.Emit(OpCodes.Ldloc, valLoc);
            if (min != 0)
            {
                il.Emit(OpCodes.Ldc_I4, min);
                il.Emit(OpCodes.Sub);
            }
            il.Emit(OpCodes.Ldc_I4, bits);
            il.Emit(OpCodes.Call, MFastBfWriteBits);
            return;
        }
        if (t.IsArray)
        {
            EmitWriteArray(il, t.GetElementType()!, valLoc, attr, msgArg, bfArg, activeStack, depth);
            return;
        }
        if (t.IsGenericType && immArrayGenericType != null && t.GetGenericTypeDefinition() == immArrayGenericType)
        {
            Type elemType = t.GetGenericArguments()[0];
            MethodInfo asArr = immAsArrayOpen!.MakeGenericMethod(elemType);
            LocalBuilder arrLoc = il.DeclareLocal(elemType.MakeArrayType());
            il.Emit(OpCodes.Ldloc, valLoc);
            il.Emit(OpCodes.Call, asArr);
            il.Emit(OpCodes.Stloc, arrLoc);
            EmitWriteArray(il, elemType, arrLoc, attr, msgArg, bfArg, activeStack, depth);
            return;
        }
        if (Nullable.GetUnderlyingType(t) is Type nt)
        {
            Label lblNone = il.DefineLabel();
            Label lblDone = il.DefineLabel();
            MethodInfo getHasValue = t.GetProperty("HasValue")!.GetMethod!;
            MethodInfo getValue = t.GetProperty("Value")!.GetMethod!;

            il.Emit(OpCodes.Ldloca, valLoc);
            il.Emit(OpCodes.Call, getHasValue);
            il.Emit(OpCodes.Brfalse, lblNone);

            EmitLdarg(il, bfArg);
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Call, MFastBfWriteBool);

            LocalBuilder innerLoc = il.DeclareLocal(nt);
            il.Emit(OpCodes.Ldloca, valLoc);
            il.Emit(OpCodes.Call, getValue);
            il.Emit(OpCodes.Stloc, innerLoc);
            EmitWriteValue(il, nt, innerLoc, attr, msgArg, bfArg, activeStack, depth);
            il.Emit(OpCodes.Br, lblDone);

            il.MarkLabel(lblNone);
            EmitLdarg(il, bfArg);
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Call, MFastBfWriteBool);

            il.MarkLabel(lblDone);
            return;
        }
        if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(Option<>))
        {
            Type innerType = t.GetGenericArguments()[0];
            Label lblNone = il.DefineLabel();
            Label lblDone = il.DefineLabel();
            MethodInfo tryUnwrap = t.GetMethod("TryUnwrap", BindingFlags.Public | BindingFlags.Instance, null, new[] { innerType.MakeByRefType() }, null)!;

            LocalBuilder innerLoc = il.DeclareLocal(innerType);
            il.Emit(OpCodes.Ldloca, valLoc);
            il.Emit(OpCodes.Ldloca, innerLoc);
            il.Emit(OpCodes.Call, tryUnwrap);
            il.Emit(OpCodes.Brfalse, lblNone);

            EmitLdarg(il, bfArg);
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Call, MFastBfWriteBool);
            EmitWriteValue(il, innerType, innerLoc, attr, msgArg, bfArg, activeStack, depth);
            il.Emit(OpCodes.Br, lblDone);

            il.MarkLabel(lblNone);
            EmitLdarg(il, bfArg);
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Call, MFastBfWriteBool);

            il.MarkLabel(lblDone);
            return;
        }
        if (typeof(INetSerializableStruct).IsAssignableFrom(t))
        {
            if (!t.IsValueType)
            {
                Label lblNotNull = il.DefineLabel();
                il.Emit(OpCodes.Ldloc, valLoc);
                il.Emit(OpCodes.Brtrue_S, lblNotNull);
                il.Emit(OpCodes.Ldstr, "serializableStruct");
                il.Emit(OpCodes.Call, MThrowNullArg);
                il.MarkLabel(lblNotNull);
            }

            if (depth < 4 && activeStack.Add(t))
            {
                List<MemberPlan>? nestedMembers = DiscoverMembers(t);
                if (nestedMembers != null && nestedMembers.Count > 0)
                {
                    if (t.IsValueType)
                    {
                        LocalBuilder ptrLoc = il.DeclareLocal(t.MakeByRefType());
                        il.Emit(OpCodes.Ldloca, valLoc);
                        il.Emit(OpCodes.Stloc, ptrLoc);
                        EmitWriteMembers(il, t, nestedMembers, ptrLoc, isByRef: true, msgArg, bfArg, activeStack, depth + 1);
                    }
                    else
                    {
                        EmitWriteMembers(il, t, nestedMembers, valLoc, isByRef: false, msgArg, bfArg, activeStack, depth + 1);
                    }
                }
                activeStack.Remove(t);
            }
            else
            {
                EnsureNestedHelpers(t);
                il.Emit(OpCodes.Ldtoken, t);
                il.Emit(OpCodes.Call, typeof(Type).GetMethod(nameof(Type.GetTypeFromHandle))!);
                il.Emit(OpCodes.Ldloc, valLoc);
                if (t.IsValueType) { il.Emit(OpCodes.Box, t); }
                EmitLdarg(il, msgArg);
                EmitLdarg(il, bfArg);
                il.Emit(OpCodes.Call, MInvokeNestedWriter);
            }
            return;
        }

        throw new NotSupportedException($"Unsupported INetSerializableStruct write type: {t}");
    }

    private static void EmitWriteSingleValue(ILGenerator il, LocalBuilder valLoc, NetworkSerialize attr, int msgArg, int bfArg)
    {
        if (attr.MinValueFloat > float.MinValue || attr.MaxValueFloat < float.MaxValue)
        {
            EmitLdarg(il, bfArg);
            il.Emit(OpCodes.Ldloc, valLoc);
            il.Emit(OpCodes.Ldc_R4, attr.MinValueFloat);
            il.Emit(OpCodes.Ldc_R4, attr.MaxValueFloat);
            il.Emit(OpCodes.Ldc_I4, attr.NumberOfBits);
            il.Emit(OpCodes.Call, MFastBfWriteFloat);
        }
        else
        {
            EmitLdarg(il, msgArg);
            il.Emit(OpCodes.Ldloc, valLoc);
            il.Emit(OpCodes.Callvirt, MWriteSingle);
        }
    }

    private static void EmitWriteArray(
        ILGenerator il,
        Type elemType,
        LocalBuilder arrLoc,
        NetworkSerialize attr,
        int msgArg,
        int bfArg,
        HashSet<Type> activeStack,
        int depth)
    {
        Label lblNotNull = il.DefineLabel();
        il.Emit(OpCodes.Ldloc, arrLoc);
        il.Emit(OpCodes.Brtrue_S, lblNotNull);
        il.Emit(OpCodes.Ldstr, "array");
        il.Emit(OpCodes.Call, MThrowNullArg);
        il.MarkLabel(lblNotNull);

        int lenBits = BitsToHoldUInt((uint)attr.ArrayMaxSize);
        LocalBuilder lenLoc = il.DeclareLocal(typeof(int));
        il.Emit(OpCodes.Ldloc, arrLoc);
        il.Emit(OpCodes.Ldlen);
        il.Emit(OpCodes.Conv_I4);
        il.Emit(OpCodes.Stloc, lenLoc);

        EmitLdarg(il, bfArg);
        il.Emit(OpCodes.Ldloc, lenLoc);
        il.Emit(OpCodes.Ldc_I4, lenBits);
        il.Emit(OpCodes.Call, MFastBfWriteBits);

        if (elemType == typeof(byte))
        {
            Label lblEmpty = il.DefineLabel();
            il.Emit(OpCodes.Ldloc, lenLoc);
            il.Emit(OpCodes.Brfalse_S, lblEmpty);
            EmitLdarg(il, msgArg);
            il.Emit(OpCodes.Ldloc, arrLoc);
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Ldloc, lenLoc);
            il.Emit(OpCodes.Callvirt, MWriteBytes);
            il.MarkLabel(lblEmpty);
            return;
        }

        LocalBuilder idxLoc = il.DeclareLocal(typeof(int));
        LocalBuilder elemLoc = il.DeclareLocal(elemType);
        Label lblCheck = il.DefineLabel();
        Label lblBody = il.DefineLabel();

        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Stloc, idxLoc);
        il.Emit(OpCodes.Br, lblCheck);

        il.MarkLabel(lblBody);
        il.Emit(OpCodes.Ldloc, arrLoc);
        il.Emit(OpCodes.Ldloc, idxLoc);
        il.Emit(OpCodes.Ldelem, elemType);
        il.Emit(OpCodes.Stloc, elemLoc);
        EmitWriteValue(il, elemType, elemLoc, attr, msgArg, bfArg, activeStack, depth);

        il.Emit(OpCodes.Ldloc, idxLoc);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Stloc, idxLoc);

        il.MarkLabel(lblCheck);
        il.Emit(OpCodes.Ldloc, idxLoc);
        il.Emit(OpCodes.Ldloc, lenLoc);
        il.Emit(OpCodes.Blt, lblBody);
    }

    private static void EmitReadMembers(
        ILGenerator il,
        Type ownerType,
        List<MemberPlan> members,
        LocalBuilder ownerLoc,
        bool isByRef,
        LocalBuilder incLoc,
        LocalBuilder bfLoc,
        HashSet<Type> activeStack,
        int depth)
    {
        for (int i = 0; i < members.Count; i++)
        {
            MemberPlan m = members[i];
            LocalBuilder valLoc = il.DeclareLocal(m.MemberType);
            EmitReadValue(il, m.MemberType, valLoc, m.Attribute, incLoc, bfLoc, activeStack, depth);

            il.Emit(OpCodes.Ldloc, ownerLoc);
            il.Emit(OpCodes.Ldloc, valLoc);
            if (m.Member is FieldInfo fi)
            {
                il.Emit(OpCodes.Stfld, fi);
            }
            else
            {
                PropertyInfo pi = (PropertyInfo)m.Member;
                MethodInfo setter = pi.SetMethod!;
                il.Emit(isByRef ? OpCodes.Call : OpCodes.Callvirt, setter);
            }
        }
    }

    private static void EmitReadValue(
        ILGenerator il,
        Type t,
        LocalBuilder destLoc,
        NetworkSerialize attr,
        LocalBuilder incLoc,
        LocalBuilder bfLoc,
        HashSet<Type> activeStack,
        int depth)
    {
        if (t == typeof(bool))
        {
            il.Emit(OpCodes.Ldloc, bfLoc);
            il.Emit(OpCodes.Call, MFastBfReadBool);
            il.Emit(OpCodes.Stloc, destLoc);
            return;
        }
        if (t == typeof(byte))
        {
            il.Emit(OpCodes.Ldloc, incLoc);
            il.Emit(OpCodes.Callvirt, MReadByte);
            il.Emit(OpCodes.Stloc, destLoc);
            return;
        }
        if (t == typeof(ushort))
        {
            il.Emit(OpCodes.Ldloc, incLoc);
            il.Emit(OpCodes.Callvirt, MReadUInt16);
            il.Emit(OpCodes.Stloc, destLoc);
            return;
        }
        if (t == typeof(short))
        {
            il.Emit(OpCodes.Ldloc, incLoc);
            il.Emit(OpCodes.Callvirt, MReadInt16);
            il.Emit(OpCodes.Stloc, destLoc);
            return;
        }
        if (t == typeof(uint))
        {
            il.Emit(OpCodes.Ldloc, incLoc);
            il.Emit(OpCodes.Callvirt, MReadUInt32);
            il.Emit(OpCodes.Stloc, destLoc);
            return;
        }
        if (t == typeof(int))
        {
            if (attr.MinValueInt > int.MinValue || attr.MaxValueInt < int.MaxValue)
            {
                int bits = BitsToHoldUInt((uint)(attr.MaxValueInt - attr.MinValueInt));
                il.Emit(OpCodes.Ldloc, bfLoc);
                il.Emit(OpCodes.Ldc_I4, bits);
                il.Emit(OpCodes.Call, MFastBfReadBits);
                if (attr.MinValueInt != 0)
                {
                    il.Emit(OpCodes.Ldc_I4, attr.MinValueInt);
                    il.Emit(OpCodes.Add);
                }
                il.Emit(OpCodes.Stloc, destLoc);
            }
            else
            {
                il.Emit(OpCodes.Ldloc, incLoc);
                il.Emit(OpCodes.Callvirt, MReadInt32);
                il.Emit(OpCodes.Stloc, destLoc);
            }
            return;
        }
        if (t == typeof(ulong))
        {
            il.Emit(OpCodes.Ldloc, incLoc);
            il.Emit(OpCodes.Callvirt, MReadUInt64);
            il.Emit(OpCodes.Stloc, destLoc);
            return;
        }
        if (t == typeof(long))
        {
            il.Emit(OpCodes.Ldloc, incLoc);
            il.Emit(OpCodes.Callvirt, MReadInt64);
            il.Emit(OpCodes.Stloc, destLoc);
            return;
        }
        if (t == typeof(float))
        {
            EmitReadSingleValue(il, destLoc, attr, incLoc, bfLoc);
            return;
        }
        if (t == typeof(double))
        {
            il.Emit(OpCodes.Ldloc, incLoc);
            il.Emit(OpCodes.Callvirt, MReadDouble);
            il.Emit(OpCodes.Stloc, destLoc);
            return;
        }
        if (t == typeof(string))
        {
            il.Emit(OpCodes.Ldloc, incLoc);
            il.Emit(OpCodes.Callvirt, MReadString);
            il.Emit(OpCodes.Stloc, destLoc);
            return;
        }
        if (t == typeof(NetLimitedString))
        {
            il.Emit(OpCodes.Ldloc, incLoc);
            il.Emit(OpCodes.Callvirt, MReadString);
            il.Emit(OpCodes.Newobj, CNetLimited);
            il.Emit(OpCodes.Stloc, destLoc);
            return;
        }
        if (t == typeof(Identifier))
        {
            il.Emit(OpCodes.Ldloc, incLoc);
            il.Emit(OpCodes.Callvirt, MReadIdentifier);
            il.Emit(OpCodes.Stloc, destLoc);
            return;
        }
        if (t == typeof(AccountId))
        {
            il.Emit(OpCodes.Ldloc, incLoc);
            il.Emit(OpCodes.Call, MReadAccountId);
            il.Emit(OpCodes.Stloc, destLoc);
            return;
        }
        if (t == typeof(Color))
        {
            il.Emit(OpCodes.Ldloc, incLoc);
            il.Emit(OpCodes.Callvirt, attr.IncludeColorAlpha ? MReadColorRgba : MReadColorRgb);
            il.Emit(OpCodes.Stloc, destLoc);
            return;
        }
        if (t == typeof(Vector2))
        {
            LocalBuilder locX = il.DeclareLocal(typeof(float));
            LocalBuilder locY = il.DeclareLocal(typeof(float));
            EmitReadSingleValue(il, locX, attr, incLoc, bfLoc);
            EmitReadSingleValue(il, locY, attr, incLoc, bfLoc);
            il.Emit(OpCodes.Ldloc, locX);
            il.Emit(OpCodes.Ldloc, locY);
            il.Emit(OpCodes.Newobj, CVec2);
            il.Emit(OpCodes.Stloc, destLoc);
            return;
        }
        if (t == typeof(SerializableDateTime))
        {
            il.Emit(OpCodes.Ldloc, incLoc);
            il.Emit(OpCodes.Call, MReadDateTime);
            il.Emit(OpCodes.Stloc, destLoc);
            return;
        }
        if (t.IsEnum)
        {
            GetEnumMeta(t, out int min, out int max, out bool isFlags, out bool isContiguous, out int sparseSetIndex);
            int bits = BitsToHoldUInt((uint)(max - min));
            int enumNameIdx = RegisterEnumName(t);

            LocalBuilder locRaw = il.DeclareLocal(typeof(int));
            il.Emit(OpCodes.Ldloc, bfLoc);
            il.Emit(OpCodes.Ldc_I4, bits);
            il.Emit(OpCodes.Call, MFastBfReadBits);
            if (min != 0)
            {
                il.Emit(OpCodes.Ldc_I4, min);
                il.Emit(OpCodes.Add);
            }
            il.Emit(OpCodes.Stloc, locRaw);

            if (!isFlags)
            {
                if (isContiguous)
                {
                    Label lblOk = il.DefineLabel();
                    uint span = (uint)(max - min);
                    il.Emit(OpCodes.Ldloc, locRaw);
                    if (min != 0)
                    {
                        il.Emit(OpCodes.Ldc_I4, min);
                        il.Emit(OpCodes.Sub);
                    }
                    il.Emit(OpCodes.Ldc_I4, unchecked((int)span));
                    il.Emit(OpCodes.Ble_Un_S, lblOk);
                    il.Emit(OpCodes.Ldc_I4, enumNameIdx);
                    il.Emit(OpCodes.Ldloc, locRaw);
                    il.Emit(OpCodes.Call, MThrowInvalidEnum);
                    il.MarkLabel(lblOk);
                }
                else
                {
                    il.Emit(OpCodes.Ldc_I4, sparseSetIndex);
                    il.Emit(OpCodes.Ldc_I4, enumNameIdx);
                    il.Emit(OpCodes.Ldloc, locRaw);
                    il.Emit(OpCodes.Call, MValidateSparseEnum);
                }
            }

            il.Emit(OpCodes.Ldloc, locRaw);
            Type enumUnderlying = Enum.GetUnderlyingType(t);
            if (enumUnderlying == typeof(byte)) { il.Emit(OpCodes.Conv_U1); }
            else if (enumUnderlying == typeof(sbyte)) { il.Emit(OpCodes.Conv_I1); }
            else if (enumUnderlying == typeof(short)) { il.Emit(OpCodes.Conv_I2); }
            else if (enumUnderlying == typeof(ushort)) { il.Emit(OpCodes.Conv_U2); }
            il.Emit(OpCodes.Stloc, destLoc);
            return;
        }
        if (t.IsArray)
        {
            EmitReadArray(il, t.GetElementType()!, destLoc, attr, incLoc, bfLoc, activeStack, depth);
            return;
        }
        if (t.IsGenericType && immArrayGenericType != null && t.GetGenericTypeDefinition() == immArrayGenericType)
        {
            Type elemType = t.GetGenericArguments()[0];
            MethodInfo asImm = immAsImmutableOpen!.MakeGenericMethod(elemType);
            LocalBuilder arrLoc = il.DeclareLocal(elemType.MakeArrayType());
            EmitReadArray(il, elemType, arrLoc, attr, incLoc, bfLoc, activeStack, depth);
            il.Emit(OpCodes.Ldloc, arrLoc);
            il.Emit(OpCodes.Call, asImm);
            il.Emit(OpCodes.Stloc, destLoc);
            return;
        }
        if (Nullable.GetUnderlyingType(t) is Type nt)
        {
            Label lblNone = il.DefineLabel();
            Label lblDone = il.DefineLabel();
            ConstructorInfo nullableCtor = t.GetConstructor(new[] { nt })!;

            il.Emit(OpCodes.Ldloc, bfLoc);
            il.Emit(OpCodes.Call, MFastBfReadBool);
            il.Emit(OpCodes.Brfalse, lblNone);

            LocalBuilder innerLoc = il.DeclareLocal(nt);
            EmitReadValue(il, nt, innerLoc, attr, incLoc, bfLoc, activeStack, depth);
            il.Emit(OpCodes.Ldloc, innerLoc);
            il.Emit(OpCodes.Newobj, nullableCtor);
            il.Emit(OpCodes.Stloc, destLoc);
            il.Emit(OpCodes.Br, lblDone);

            il.MarkLabel(lblNone);
            il.Emit(OpCodes.Ldloca, destLoc);
            il.Emit(OpCodes.Initobj, t);

            il.MarkLabel(lblDone);
            return;
        }
        if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(Option<>))
        {
            Type innerType = t.GetGenericArguments()[0];
            Label lblNone = il.DefineLabel();
            Label lblDone = il.DefineLabel();
            MethodInfo mSome = t.GetMethod("Some", BindingFlags.Public | BindingFlags.Static, null, new[] { innerType }, null)!;
            MethodInfo mNone = t.GetMethod("None", BindingFlags.Public | BindingFlags.Static, null, Type.EmptyTypes, null)!;

            il.Emit(OpCodes.Ldloc, bfLoc);
            il.Emit(OpCodes.Call, MFastBfReadBool);
            il.Emit(OpCodes.Brfalse, lblNone);

            LocalBuilder innerLoc = il.DeclareLocal(innerType);
            EmitReadValue(il, innerType, innerLoc, attr, incLoc, bfLoc, activeStack, depth);
            il.Emit(OpCodes.Ldloc, innerLoc);
            il.Emit(OpCodes.Call, mSome);
            il.Emit(OpCodes.Stloc, destLoc);
            il.Emit(OpCodes.Br, lblDone);

            il.MarkLabel(lblNone);
            il.Emit(OpCodes.Call, mNone);
            il.Emit(OpCodes.Stloc, destLoc);

            il.MarkLabel(lblDone);
            return;
        }
        if (typeof(INetSerializableStruct).IsAssignableFrom(t))
        {
            if (depth < 4 && activeStack.Add(t))
            {
                List<MemberPlan>? nestedMembers = DiscoverMembers(t);
                if (t.IsValueType)
                {
                    il.Emit(OpCodes.Ldloca, destLoc);
                    il.Emit(OpCodes.Initobj, t);
                    if (nestedMembers != null && nestedMembers.Count > 0)
                    {
                        LocalBuilder ptrLoc = il.DeclareLocal(t.MakeByRefType());
                        il.Emit(OpCodes.Ldloca, destLoc);
                        il.Emit(OpCodes.Stloc, ptrLoc);
                        EmitReadMembers(il, t, nestedMembers, ptrLoc, isByRef: true, incLoc, bfLoc, activeStack, depth + 1);
                    }
                }
                else
                {
                    ConstructorInfo ctor = t.GetConstructor(AF, null, Type.EmptyTypes, null)!;
                    il.Emit(OpCodes.Newobj, ctor);
                    il.Emit(OpCodes.Stloc, destLoc);
                    if (nestedMembers != null && nestedMembers.Count > 0)
                    {
                        EmitReadMembers(il, t, nestedMembers, destLoc, isByRef: false, incLoc, bfLoc, activeStack, depth + 1);
                    }
                }
                activeStack.Remove(t);
            }
            else
            {
                EnsureNestedHelpers(t);
                il.Emit(OpCodes.Ldtoken, t);
                il.Emit(OpCodes.Call, typeof(Type).GetMethod(nameof(Type.GetTypeFromHandle))!);
                il.Emit(OpCodes.Ldloc, incLoc);
                il.Emit(OpCodes.Ldloc, bfLoc);
                il.Emit(OpCodes.Call, MInvokeNestedReader);
                il.Emit(t.IsValueType ? OpCodes.Unbox_Any : OpCodes.Castclass, t);
                il.Emit(OpCodes.Stloc, destLoc);
            }
            return;
        }

        throw new NotSupportedException($"Unsupported INetSerializableStruct read type: {t}");
    }

    private static void EmitReadSingleValue(ILGenerator il, LocalBuilder destLoc, NetworkSerialize attr, LocalBuilder incLoc, LocalBuilder bfLoc)
    {
        if (attr.MinValueFloat > float.MinValue || attr.MaxValueFloat < float.MaxValue)
        {
            il.Emit(OpCodes.Ldloc, bfLoc);
            il.Emit(OpCodes.Ldc_R4, attr.MinValueFloat);
            il.Emit(OpCodes.Ldc_R4, attr.MaxValueFloat);
            il.Emit(OpCodes.Ldc_I4, attr.NumberOfBits);
            il.Emit(OpCodes.Call, MFastBfReadFloat);
            il.Emit(OpCodes.Stloc, destLoc);
        }
        else
        {
            il.Emit(OpCodes.Ldloc, incLoc);
            il.Emit(OpCodes.Callvirt, MReadSingle);
            il.Emit(OpCodes.Stloc, destLoc);
        }
    }

    private static void EmitReadArray(
        ILGenerator il,
        Type elemType,
        LocalBuilder destLoc,
        NetworkSerialize attr,
        LocalBuilder incLoc,
        LocalBuilder bfLoc,
        HashSet<Type> activeStack,
        int depth)
    {
        int lenBits = BitsToHoldUInt((uint)attr.ArrayMaxSize);
        LocalBuilder lenLoc = il.DeclareLocal(typeof(int));
        il.Emit(OpCodes.Ldloc, bfLoc);
        il.Emit(OpCodes.Ldc_I4, lenBits);
        il.Emit(OpCodes.Call, MFastBfReadBits);
        il.Emit(OpCodes.Stloc, lenLoc);

        if (elemType == typeof(byte))
        {
            il.Emit(OpCodes.Ldloc, incLoc);
            il.Emit(OpCodes.Ldloc, lenLoc);
            il.Emit(OpCodes.Callvirt, MReadBytes);
            il.Emit(OpCodes.Stloc, destLoc);
            return;
        }

        LocalBuilder arrLoc = il.DeclareLocal(elemType.MakeArrayType());
        LocalBuilder idxLoc = il.DeclareLocal(typeof(int));
        LocalBuilder elemLoc = il.DeclareLocal(elemType);
        Label lblCheck = il.DefineLabel();
        Label lblBody = il.DefineLabel();

        il.Emit(OpCodes.Ldloc, lenLoc);
        il.Emit(OpCodes.Newarr, elemType);
        il.Emit(OpCodes.Stloc, arrLoc);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Stloc, idxLoc);
        il.Emit(OpCodes.Br, lblCheck);

        il.MarkLabel(lblBody);
        EmitReadValue(il, elemType, elemLoc, attr, incLoc, bfLoc, activeStack, depth);
        il.Emit(OpCodes.Ldloc, arrLoc);
        il.Emit(OpCodes.Ldloc, idxLoc);
        il.Emit(OpCodes.Ldloc, elemLoc);
        il.Emit(OpCodes.Stelem, elemType);

        il.Emit(OpCodes.Ldloc, idxLoc);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Stloc, idxLoc);

        il.MarkLabel(lblCheck);
        il.Emit(OpCodes.Ldloc, idxLoc);
        il.Emit(OpCodes.Ldloc, lenLoc);
        il.Emit(OpCodes.Blt, lblBody);

        il.Emit(OpCodes.Ldloc, arrLoc);
        il.Emit(OpCodes.Stloc, destLoc);
    }

    private static void GetEnumMeta(
        Type enumType,
        out int min,
        out int max,
        out bool isFlags,
        out bool isContiguous,
        out int sparseSetIndex)
    {
        Array vals = Enum.GetValues(enumType);
        var set = new HashSet<int>(vals.Length);
        min = int.MaxValue;
        max = int.MinValue;
        for (int i = 0; i < vals.Length; i++)
        {
            int v = Convert.ToInt32(vals.GetValue(i)!);
            set.Add(v);
            if (v < min) { min = v; }
            if (v > max) { max = v; }
        }
        isFlags = enumType.GetCustomAttribute<FlagsAttribute>() != null;
        long expectedCount = (long)max - min + 1L;
        isContiguous = set.Count == expectedCount;
        if (!isFlags && !isContiguous)
        {
            sparseSetIndex = sparseEnumValidSets.Count;
            sparseEnumValidSets.Add(set);
        }
        else
        {
            sparseSetIndex = -1;
        }
    }

    private static int RegisterEnumName(Type enumType)
    {
        int idx = enumTypeNames.Count;
        enumTypeNames.Add(enumType.ToString());
        return idx;
    }

    private static SerializableProperty[] ComputeFilteredProperties(
        Dictionary<Identifier, SerializableProperty> dict,
        Type attrType)
    {
        List<SerializableProperty>? matches = null;
        foreach (SerializableProperty prop in dict.Values)
        {
            Attribute[] attrs = prop.Attributes;
            for (int i = 0; i < attrs.Length; i++)
            {
                if (attrType.IsInstanceOfType(attrs[i]))
                {
                    (matches ??= new List<SerializableProperty>()).Add(prop);
                    break;
                }
            }
        }
        return matches == null ? Array.Empty<SerializableProperty>() : matches.ToArray();
    }

    private static Func<Attribute, ISerializableEntity, bool>? BuildConditionallyEditableInvoker(Type condType)
    {
        MethodInfo? mIsEditable = condType.GetMethod(
            "IsEditable",
            AF,
            null,
            new[] { typeof(ISerializableEntity) },
            null);
        if (mIsEditable == null || mIsEditable.ReturnType != typeof(bool)) { return null; }

        var dm = new DynamicMethod(
            "BaroTurbo_ConditionallyEditable_IsEditable",
            typeof(bool),
            new[] { typeof(Attribute), typeof(ISerializableEntity) },
            condType,
            skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Castclass, condType);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Callvirt, mIsEditable);
        il.Emit(OpCodes.Ret);
        return (Func<Attribute, ISerializableEntity, bool>)dm.CreateDelegate(typeof(Func<Attribute, ISerializableEntity, bool>));
    }

    private static SerializableProperty[] GetCachedPropertiesArray(ISerializableEntity obj, Type attrType)
    {
        Dictionary<Identifier, SerializableProperty> dict = obj.SerializableProperties;
        if (dict == null)
        {
            throw new NullReferenceException("SerializableProperties is null.");
        }

        int curCount = dict.Count;
        if (curCount == 0)
        {
            return Array.Empty<SerializableProperty>();
        }

        ConditionalWeakTable<Dictionary<Identifier, SerializableProperty>, FilteredPropBucket>? table = filteredPropsCache;
        if (table == null)
        {
            return ComputeFilteredProperties(dict, attrType);
        }

        Type? condType = conditionallyEditableType;
        FilteredPropBucket bucket = table.GetOrCreateValue(dict);
        if (Volatile.Read(ref bucket.CountAtCache) == curCount)
        {
            if (attrType == typeof(Editable))
            {
                SerializableProperty[]? arr = Volatile.Read(ref bucket.Editable);
                if (arr != null) { return arr; }
            }
            else if (attrType == typeof(InGameEditable))
            {
                SerializableProperty[]? arr = Volatile.Read(ref bucket.InGameEditable);
                if (arr != null) { return arr; }
            }
            else if (ReferenceEquals(attrType, condType))
            {
                SerializableProperty[]? arr = Volatile.Read(ref bucket.ConditionallyEditable);
                if (arr != null) { return arr; }
            }
            else if (attrType == typeof(Serialize))
            {
                SerializableProperty[]? arr = Volatile.Read(ref bucket.Serialize);
                if (arr != null) { return arr; }
            }
        }

        lock (bucket)
        {
            if (bucket.CountAtCache != curCount)
            {
                bucket.Editable = null;
                bucket.InGameEditable = null;
                bucket.ConditionallyEditable = null;
                bucket.Serialize = null;
                bucket.Others?.Clear();
                Volatile.Write(ref bucket.CountAtCache, curCount);
            }

            if (attrType == typeof(Editable))
            {
                SerializableProperty[] arr = bucket.Editable ?? ComputeFilteredProperties(dict, typeof(Editable));
                Volatile.Write(ref bucket.Editable, arr);
                return arr;
            }
            if (attrType == typeof(InGameEditable))
            {
                SerializableProperty[] arr = bucket.InGameEditable ?? ComputeFilteredProperties(dict, typeof(InGameEditable));
                Volatile.Write(ref bucket.InGameEditable, arr);
                return arr;
            }
            if (ReferenceEquals(attrType, condType))
            {
                SerializableProperty[] arr = bucket.ConditionallyEditable ?? ComputeFilteredProperties(dict, attrType);
                Volatile.Write(ref bucket.ConditionallyEditable, arr);
                return arr;
            }
            if (attrType == typeof(Serialize))
            {
                SerializableProperty[] arr = bucket.Serialize ?? ComputeFilteredProperties(dict, typeof(Serialize));
                Volatile.Write(ref bucket.Serialize, arr);
                return arr;
            }

            bucket.Others ??= new Dictionary<Type, SerializableProperty[]>();
            if (!bucket.Others.TryGetValue(attrType, out SerializableProperty[]? other))
            {
                other = ComputeFilteredProperties(dict, attrType);
                bucket.Others[attrType] = other;
            }
            return other;
        }
    }

    public static List<SerializableProperty> GetCachedProperties<T>(ISerializableEntity obj)
    {
        FastSerializablePropLookups++;
        SerializableProperty[] cached = GetCachedPropertiesArray(obj, typeof(T));
        if (cached.Length == 0)
        {
            return new List<SerializableProperty>();
        }
        var result = new List<SerializableProperty>(cached.Length);
        CollectionsMarshal.SetCount(result, cached.Length);
        cached.AsSpan().CopyTo(CollectionsMarshal.AsSpan(result));
        return result;
    }

    public static List<(object obj, SerializableProperty property)> GetCachedItemProperties<T>(Item item)
    {
        FastSerializablePropLookups++;
        Type attrType = typeof(T);
        SerializableProperty[] itemProps = GetCachedPropertiesArray(item, attrType);
        List<ItemComponent> comps = item.Components;
        int total = itemProps.Length;
        for (int i = 0; i < comps.Count; i++)
        {
            total += GetCachedPropertiesArray(comps[i], attrType).Length;
        }
        var result = new List<(object obj, SerializableProperty property)>(total);
        for (int i = 0; i < itemProps.Length; i++)
        {
            result.Add((item, itemProps[i]));
        }
        for (int i = 0; i < comps.Count; i++)
        {
            ItemComponent ic = comps[i];
            SerializableProperty[] compProps = GetCachedPropertiesArray(ic, attrType);
            for (int j = 0; j < compProps.Length; j++)
            {
                result.Add((ic, compProps[j]));
            }
        }
        return result;
    }

    private static bool Pre_Item_GetInGameEditableProperties(
        Item __instance,
        bool ignoreConditions,
        ref List<(object obj, SerializableProperty property)> __result)
    {
        Type? condType = conditionallyEditableType;
        var isEditableInvoker = callConditionallyEditableIsEditable;
        if (!canFastInGameEditableProps || condType == null || isEditableInvoker == null) { return true; }

        FastSerializablePropLookups++;
        List<ItemComponent> comps = __instance.Components;
        var result = new List<(object obj, SerializableProperty property)>();

        AppendConditionallyEditable(result, __instance, __instance, condType, isEditableInvoker, ignoreConditions);
        for (int i = 0; i < comps.Count; i++)
        {
            AppendConditionallyEditable(result, __instance, comps[i], condType, isEditableInvoker, ignoreConditions);
        }

        AppendInGameEditableUnique(result, __instance);
        for (int i = 0; i < comps.Count; i++)
        {
            AppendInGameEditableUnique(result, comps[i]);
        }

        __result = result;
        return false;
    }

    private static void AppendConditionallyEditable(
        List<(object obj, SerializableProperty property)> dst,
        Item ownerItem,
        ISerializableEntity entity,
        Type condType,
        Func<Attribute, ISerializableEntity, bool> isEditableInvoker,
        bool ignoreConditions)
    {
        SerializableProperty[] props = GetCachedPropertiesArray(entity, condType);
        for (int i = 0; i < props.Length; i++)
        {
            SerializableProperty p = props[i];
            if (ignoreConditions)
            {
                dst.Add((entity, p));
                continue;
            }
            Attribute[] attrs = p.Attributes;
            for (int a = 0; a < attrs.Length; a++)
            {
                if (condType.IsInstanceOfType(attrs[a]))
                {
                    if (isEditableInvoker(attrs[a], ownerItem))
                    {
                        dst.Add((entity, p));
                    }
                    break;
                }
            }
        }
    }

    private static void AppendInGameEditableUnique(
        List<(object obj, SerializableProperty property)> dst,
        ISerializableEntity entity)
    {
        SerializableProperty[] props = GetCachedPropertiesArray(entity, typeof(InGameEditable));
        for (int i = 0; i < props.Length; i++)
        {
            SerializableProperty p = props[i];
            bool duplicate = false;
            for (int j = 0; j < dst.Count; j++)
            {
                if (ReferenceEquals(dst[j].obj, entity) && ReferenceEquals(dst[j].property, p))
                {
                    duplicate = true;
                    break;
                }
            }
            if (!duplicate)
            {
                dst.Add((entity, p));
            }
        }
    }

    private static IEnumerable<CodeInstruction> Transpile_RewriteGetPropertiesCalls(
        IEnumerable<CodeInstruction> instructions)
    {
        MethodInfo? spOpen = spGetPropertiesOpen;
        MethodInfo? itemOpen = itemGetPropertiesOpen;
        MethodInfo? cachedSpOpen = cachedSpGetPropertiesOpen;
        MethodInfo? cachedItemOpen = cachedItemGetPropertiesOpen;
        if (spOpen == null || itemOpen == null || cachedSpOpen == null || cachedItemOpen == null)
        {
            lastGetPropsRewriteCount = 0;
            return instructions;
        }

        var list = new List<CodeInstruction>(instructions);
        int replaced = 0;
        for (int i = 0; i < list.Count; i++)
        {
            CodeInstruction ins = list[i];
            if ((ins.opcode == OpCodes.Call || ins.opcode == OpCodes.Callvirt)
                && ins.operand is MethodInfo mi
                && mi.IsGenericMethod)
            {
                MethodInfo def = mi.GetGenericMethodDefinition();
                if (Equals(def, spOpen))
                {
                    ins.opcode = OpCodes.Call;
                    ins.operand = cachedSpOpen.MakeGenericMethod(mi.GetGenericArguments()[0]);
                    replaced++;
                }
                else if (Equals(def, itemOpen))
                {
                    ins.opcode = OpCodes.Call;
                    ins.operand = cachedItemOpen.MakeGenericMethod(mi.GetGenericArguments()[0]);
                    replaced++;
                }
            }
        }

        lastGetPropsRewriteCount = replaced;
        return replaced > 0 ? list : instructions;
    }

#if CLIENT
    public static AfflictionPrefab? FindAfflictionPrefabByUintId(uint afflictionId)
    {
        FastAfflictionLookups++;
        ConcurrentDictionary<Identifier, PrefabSelector<AfflictionPrefab>>? rawDict = afflictionPrefabsRawDict;
        if (rawDict == null)
        {
            return AfflictionPrefab.Prefabs.Find(p => p.UintIdentifier == afflictionId);
        }
        int curCount = rawDict.Count;

        Dictionary<uint, AfflictionPrefab>? cache = afflictionByUintId;
        if (cache == null || cachedAfflictionPrefabCount != curCount)
        {
            lock (afflictionCacheLock)
            {
                if (afflictionByUintId == null || cachedAfflictionPrefabCount != curCount)
                {
                    var rebuilt = new Dictionary<uint, AfflictionPrefab>(curCount);
                    foreach (KeyValuePair<Identifier, PrefabSelector<AfflictionPrefab>> kvp in rawDict)
                    {
                        AfflictionPrefab? active = kvp.Value.ActivePrefab;
                        if (active != null)
                        {
                            rebuilt.TryAdd(active.UintIdentifier, active);
                        }
                    }
                    afflictionByUintId = rebuilt;
                    cachedAfflictionPrefabCount = curCount;
                }
                cache = afflictionByUintId;
            }
        }

        if (cache.TryGetValue(afflictionId, out AfflictionPrefab? found))
        {
            return found;
        }

        foreach (KeyValuePair<Identifier, PrefabSelector<AfflictionPrefab>> kvp in rawDict)
        {
            AfflictionPrefab? active = kvp.Value.ActivePrefab;
            if (active != null && active.UintIdentifier == afflictionId)
            {
                return active;
            }
        }
        return null;
    }

    public static bool NoneMatchingAffliction<TLimb>(
        List<(TLimb limb, AfflictionPrefab afflictionPrefab, float strength)> newAfflictions,
        Affliction affliction,
        TLimb limbHealth) where TLimb : class
    {
        FastClientHealthOps++;
        AfflictionPrefab targetPrefab = affliction.Prefab;
        int count = newAfflictions.Count;
        for (int i = 0; i < count; i++)
        {
            (TLimb limb, AfflictionPrefab afflictionPrefab, float _) = newAfflictions[i];
            if (ReferenceEquals(afflictionPrefab, targetPrefab) && ReferenceEquals(limb, limbHealth))
            {
                return false;
            }
        }
        return true;
    }

    public static Limb? FindFirstLimbForHealth<TLimb>(
        Limb[] limbs,
        List<TLimb> limbHealths,
        TLimb limb) where TLimb : class
    {
        FastClientHealthOps++;
        int targetIndex = limbHealths.IndexOf(limb);
        for (int i = 0; i < limbs.Length; i++)
        {
            Limb l = limbs[i];
            if (l.HealthIndex == targetIndex)
            {
                return l;
            }
        }
        return null;
    }

    private static IEnumerable<CodeInstruction> Transpile_CharacterHealth_ClientRead(
        IEnumerable<CodeInstruction> instructions,
        ILGenerator il)
    {
        var list = new List<CodeInstruction>(instructions);
        int totalChanges = 0;

        // Pass 1: AfflictionPrefab.Prefabs.Find(p => p.UintIdentifier == afflictionID) -> FindAfflictionPrefabByUintId(uint)
        if (afflictionPrefabsRawDict != null)
        {
            FieldInfo? prefabsField = typeof(AfflictionPrefab).GetField(nameof(AfflictionPrefab.Prefabs), BindingFlags.Public | BindingFlags.Static);
            MethodInfo? findMethod = typeof(PrefabCollection<AfflictionPrefab>).GetMethod(
                nameof(PrefabCollection<AfflictionPrefab>.Find),
                BindingFlags.Public | BindingFlags.Instance,
                null,
                new[] { typeof(Predicate<AfflictionPrefab>) },
                null);
            MethodInfo? helperMethod = typeof(NetworkingOpt).GetMethod(
                nameof(FindAfflictionPrefabByUintId),
                BindingFlags.Public | BindingFlags.Static,
                null,
                new[] { typeof(uint) },
                null);

            if (prefabsField != null && findMethod != null && helperMethod != null)
            {
                int replaced = 0;
                for (int i = 0; i + 6 < list.Count; i++)
                {
                    if (list[i].opcode != OpCodes.Ldsfld || !Equals(list[i].operand, prefabsField)) { continue; }
                    if (list[i + 4].opcode != OpCodes.Callvirt || !Equals(list[i + 4].operand, findMethod)) { continue; }
                    if (i < 4) { continue; }
                    if (list[i - 1].opcode != OpCodes.Stfld || list[i - 1].operand is not FieldInfo idField || idField.Name != "afflictionID") { continue; }

                    object? dcLocal = list[i - 4].operand;
                    if (dcLocal == null || !Equals(list[i + 1].operand, dcLocal)) { continue; }

                    int dcNewIdx = -1;
                    for (int k = i - 5; k >= Math.Max(0, i - 20); k--)
                    {
                        if (list[k].opcode == OpCodes.Newobj
                            && list[k].operand is ConstructorInfo ctor
                            && ctor.DeclaringType == idField.DeclaringType
                            && k + 1 < list.Count
                            && IsStlocMatching(list[k + 1], dcLocal))
                        {
                            dcNewIdx = k;
                            break;
                        }
                    }
                    if (dcNewIdx < 0) { continue; }

                    int errLdIdx = -1;
                    for (int k = i + 5; k + 1 < Math.Min(list.Count, i + 20); k++)
                    {
                        if (IsLdlocMatching(list[k], dcLocal)
                            && list[k + 1].opcode == OpCodes.Ldflda
                            && Equals(list[k + 1].operand, idField))
                        {
                            errLdIdx = k;
                            break;
                        }
                    }
                    if (errLdIdx < 0) { continue; }

                    LocalBuilder uintLocal = il.DeclareLocal(typeof(uint));

                    list[dcNewIdx].opcode = OpCodes.Nop;
                    list[dcNewIdx].operand = null;
                    list[dcNewIdx + 1].opcode = OpCodes.Nop;
                    list[dcNewIdx + 1].operand = null;

                    list[i - 4].opcode = OpCodes.Nop;
                    list[i - 4].operand = null;

                    list[i - 1].opcode = OpCodes.Stloc;
                    list[i - 1].operand = uintLocal;

                    list[i].opcode = OpCodes.Ldloc;
                    list[i].operand = uintLocal;
                    list[i + 1].opcode = OpCodes.Call;
                    list[i + 1].operand = helperMethod;
                    list[i + 2].opcode = OpCodes.Nop;
                    list[i + 2].operand = null;
                    list[i + 3].opcode = OpCodes.Nop;
                    list[i + 3].operand = null;
                    list[i + 4].opcode = OpCodes.Nop;
                    list[i + 4].operand = null;

                    list[errLdIdx].opcode = OpCodes.Ldloca;
                    list[errLdIdx].operand = uintLocal;
                    list[errLdIdx + 1].opcode = OpCodes.Nop;
                    list[errLdIdx + 1].operand = null;

                    replaced++;
                }

                if (replaced == 2)
                {
                    totalChanges += replaced;
                }
            }
        }

        // Pass 2: Eliminate closure + Func + enumerator in newAfflictions.None(a => affliction.Prefab == a.afflictionPrefab && limbHealth == a.limb)
        if (TryRewriteClientReadNoneClosure(list))
        {
            totalChanges++;
        }

        // Pass 3: Eliminate closure + Func + LINQ in Character.AnimController.Limbs.FirstOrDefault(l => l.HealthIndex == limbHealths.IndexOf(limb))
        if (TryRewriteClientReadLimbClosure(list, il))
        {
            totalChanges++;
        }

        if (totalChanges > 0)
        {
            clientReadTranspilerApplied = true;
            return list;
        }

        clientReadTranspilerApplied = false;
        return instructions;
    }

    private static bool TryRewriteClientReadNoneClosure(List<CodeInstruction> list)
    {
        MethodInfo? noneHelperOpen = typeof(NetworkingOpt).GetMethod(
            nameof(NoneMatchingAffliction),
            BindingFlags.Public | BindingFlags.Static);
        if (noneHelperOpen == null) { return false; }

        for (int i = 20; i + 3 < list.Count; i++)
        {
            if (list[i].opcode != OpCodes.Call
                || list[i].operand is not MethodInfo noneMethod
                || noneMethod.Name != "None"
                || noneMethod.DeclaringType?.Name != "IEnumerableExtensions")
            {
                continue;
            }

            if (list[i - 1].opcode != OpCodes.Newobj
                || list[i - 2].opcode != OpCodes.Ldftn
                || list[i - 2].operand is not MethodInfo lambdaMethod
                || lambdaMethod.DeclaringType is not Type dcType
                || !IsLdlocOperand(list[i - 3], out object? dcLocal)
                || dcLocal == null
                || list[i - 4].opcode != OpCodes.Ldfld
                || list[i - 4].operand is not FieldInfo fNewAff
                || fNewAff.Name != "newAfflictions"
                || list[i - 5].opcode != OpCodes.Ldarg_0)
            {
                continue;
            }

            int dcNewIdx = -1;
            int stAffIdx = -1;
            int stLimbIdx = -1;
            FieldInfo? fAff = null;
            FieldInfo? fLimb = null;

            for (int k = i - 6; k >= Math.Max(0, i - 25); k--)
            {
                if (stLimbIdx < 0
                    && list[k].opcode == OpCodes.Stfld
                    && list[k].operand is FieldInfo fl
                    && fl.DeclaringType == dcType
                    && fl.Name == "limbHealth"
                    && k >= 2
                    && IsLdlocMatching(list[k - 2], dcLocal)
                    && IsLdlocOperand(list[k - 1], out _))
                {
                    stLimbIdx = k;
                    fLimb = fl;
                }
                else if (stAffIdx < 0
                    && list[k].opcode == OpCodes.Stfld
                    && list[k].operand is FieldInfo fa
                    && fa.DeclaringType == dcType
                    && fa.Name == "affliction"
                    && k >= 2
                    && IsLdlocMatching(list[k - 2], dcLocal)
                    && IsLdlocOperand(list[k - 1], out _))
                {
                    stAffIdx = k;
                    fAff = fa;
                }
                else if (dcNewIdx < 0
                    && list[k].opcode == OpCodes.Newobj
                    && list[k].operand is ConstructorInfo ctor
                    && ctor.DeclaringType == dcType
                    && k + 1 < list.Count
                    && IsStlocMatching(list[k + 1], dcLocal))
                {
                    dcNewIdx = k;
                }
            }

            if (dcNewIdx < 0 || stAffIdx < 0 || stLimbIdx < 0 || fAff == null || fLimb == null)
            {
                continue;
            }

            int useAffIdx = -1;
            for (int k = i + 1; k + 1 < Math.Min(list.Count, i + 8); k++)
            {
                if (IsLdlocMatching(list[k], dcLocal)
                    && list[k + 1].opcode == OpCodes.Ldfld
                    && Equals(list[k + 1].operand, fAff))
                {
                    useAffIdx = k;
                    break;
                }
            }
            if (useAffIdx < 0) { continue; }

            // Safety: ensure dcLocal is not referenced anywhere else in the method.
            bool extraRef = false;
            for (int k = 0; k < list.Count; k++)
            {
                if (k == dcNewIdx + 1 || k == stAffIdx - 2 || k == stLimbIdx - 2 || k == i - 3 || k == useAffIdx)
                {
                    continue;
                }
                if (ReferencesLocal(list[k], dcLocal))
                {
                    extraRef = true;
                    break;
                }
            }
            if (extraRef) { continue; }

            MethodInfo closedHelper = noneHelperOpen.MakeGenericMethod(fLimb.FieldType);
            OpCode affLdOp = list[stAffIdx - 1].opcode;
            object? affLdOperand = list[stAffIdx - 1].operand;
            OpCode limbLdOp = list[stLimbIdx - 1].opcode;
            object? limbLdOperand = list[stLimbIdx - 1].operand;

            list[dcNewIdx].opcode = OpCodes.Nop;
            list[dcNewIdx].operand = null;
            list[dcNewIdx + 1].opcode = OpCodes.Nop;
            list[dcNewIdx + 1].operand = null;

            list[stAffIdx - 2].opcode = OpCodes.Nop;
            list[stAffIdx - 2].operand = null;
            list[stAffIdx - 1].opcode = OpCodes.Nop;
            list[stAffIdx - 1].operand = null;
            list[stAffIdx].opcode = OpCodes.Nop;
            list[stAffIdx].operand = null;

            list[stLimbIdx - 2].opcode = OpCodes.Nop;
            list[stLimbIdx - 2].operand = null;
            list[stLimbIdx - 1].opcode = OpCodes.Nop;
            list[stLimbIdx - 1].operand = null;
            list[stLimbIdx].opcode = OpCodes.Nop;
            list[stLimbIdx].operand = null;

            list[i - 3].opcode = affLdOp;
            list[i - 3].operand = affLdOperand;
            list[i - 2].opcode = limbLdOp;
            list[i - 2].operand = limbLdOperand;
            list[i - 1].opcode = OpCodes.Call;
            list[i - 1].operand = closedHelper;
            list[i].opcode = OpCodes.Nop;
            list[i].operand = null;

            list[useAffIdx].opcode = affLdOp;
            list[useAffIdx].operand = affLdOperand;
            list[useAffIdx + 1].opcode = OpCodes.Nop;
            list[useAffIdx + 1].operand = null;

            return true;
        }

        return false;
    }

    private static bool TryRewriteClientReadLimbClosure(List<CodeInstruction> list, ILGenerator il)
    {
        MethodInfo? findLimbOpen = typeof(NetworkingOpt).GetMethod(
            nameof(FindFirstLimbForHealth),
            BindingFlags.Public | BindingFlags.Static);
        FieldInfo? fLimbHealths = typeof(CharacterHealth).GetField("limbHealths", AF);
        if (findLimbOpen == null || fLimbHealths == null) { return false; }

        int fodIdx = -1;
        int getLimbsIdx = -1;
        Type? dcType = null;
        object? dcLocal = null;

        for (int i = 15; i < list.Count; i++)
        {
            if (list[i].opcode != OpCodes.Call
                || list[i].operand is not MethodInfo mi
                || mi.Name != nameof(Enumerable.FirstOrDefault)
                || mi.DeclaringType != typeof(Enumerable))
            {
                continue;
            }

            int foundGetLimbs = -1;
            Type? foundDcType = null;
            for (int k = i - 1; k >= Math.Max(0, i - 20); k--)
            {
                if (foundDcType == null
                    && list[k].opcode == OpCodes.Ldftn
                    && list[k].operand is MethodInfo lm
                    && lm.DeclaringType != null
                    && lm.DeclaringType.DeclaringType == typeof(CharacterHealth))
                {
                    foundDcType = lm.DeclaringType;
                }
                if (list[k].opcode == OpCodes.Callvirt
                    && list[k].operand is MethodInfo gm
                    && gm.Name == "get_Limbs")
                {
                    foundGetLimbs = k;
                    break;
                }
            }

            if (foundGetLimbs < 0 || foundDcType == null || foundGetLimbs + 2 >= i) { continue; }
            if (!IsLdlocOperand(list[foundGetLimbs + 1], out object? local) || local == null) { continue; }
            if (list[foundGetLimbs + 2].opcode != OpCodes.Ldfld
                || list[foundGetLimbs + 2].operand is not FieldInfo fPred
                || fPred.DeclaringType != foundDcType)
            {
                continue;
            }

            fodIdx = i;
            getLimbsIdx = foundGetLimbs;
            dcType = foundDcType;
            dcLocal = local;
            break;
        }

        if (fodIdx < 0 || getLimbsIdx < 0 || dcType == null || dcLocal == null) { return false; }

        FieldInfo? fLimb = dcType.GetField("limb", AF);
        FieldInfo? fThis = dcType.GetFields(AF).FirstOrDefault(static f => f.FieldType == typeof(CharacterHealth));
        if (fLimb == null || fThis == null) { return false; }

        int dcNewIdx = -1;
        int stThisIdx = -1;
        int stLimbIdx = -1;
        var limbReads = new List<int>();

        for (int k = 0; k < list.Count; k++)
        {
            if (k >= getLimbsIdx + 1 && k <= fodIdx) { continue; }
            if (!ReferencesLocal(list[k], dcLocal)) { continue; }

            if (k > 0
                && IsStlocMatching(list[k], dcLocal)
                && list[k - 1].opcode == OpCodes.Newobj
                && list[k - 1].operand is ConstructorInfo ctor
                && ctor.DeclaringType == dcType)
            {
                if (dcNewIdx >= 0) { return false; }
                dcNewIdx = k - 1;
                continue;
            }

            if (IsLdlocMatching(list[k], dcLocal)
                && k + 2 < list.Count
                && list[k + 1].opcode == OpCodes.Ldarg_0
                && list[k + 2].opcode == OpCodes.Stfld
                && Equals(list[k + 2].operand, fThis))
            {
                if (stThisIdx >= 0) { return false; }
                stThisIdx = k + 2;
                continue;
            }

            if (IsLdlocMatching(list[k], dcLocal)
                && k + 3 < list.Count
                && list[k + 2].opcode == OpCodes.Ldfld
                && list[k + 3].opcode == OpCodes.Stfld
                && Equals(list[k + 3].operand, fLimb))
            {
                if (stLimbIdx >= 0) { return false; }
                stLimbIdx = k + 3;
                continue;
            }

            if (IsLdlocMatching(list[k], dcLocal)
                && k + 1 < list.Count
                && list[k + 1].opcode == OpCodes.Ldfld
                && Equals(list[k + 1].operand, fLimb))
            {
                limbReads.Add(k);
                continue;
            }

            // Unexpected reference to display class local: abort safely.
            return false;
        }

        if (dcNewIdx < 0 || stThisIdx < 0 || stLimbIdx < 0 || limbReads.Count == 0) { return false; }
        if (fodIdx - getLimbsIdx < 5) { return false; }

        MethodInfo closedFindLimb = findLimbOpen.MakeGenericMethod(fLimb.FieldType);
        LocalBuilder limbLocal = il.DeclareLocal(fLimb.FieldType);

        list[dcNewIdx].opcode = OpCodes.Nop;
        list[dcNewIdx].operand = null;
        list[dcNewIdx + 1].opcode = OpCodes.Nop;
        list[dcNewIdx + 1].operand = null;

        list[stThisIdx - 2].opcode = OpCodes.Nop;
        list[stThisIdx - 2].operand = null;
        list[stThisIdx - 1].opcode = OpCodes.Nop;
        list[stThisIdx - 1].operand = null;
        list[stThisIdx].opcode = OpCodes.Nop;
        list[stThisIdx].operand = null;

        list[stLimbIdx - 3].opcode = OpCodes.Nop;
        list[stLimbIdx - 3].operand = null;
        list[stLimbIdx].opcode = OpCodes.Stloc;
        list[stLimbIdx].operand = limbLocal;

        for (int r = 0; r < limbReads.Count; r++)
        {
            int idx = limbReads[r];
            list[idx].opcode = OpCodes.Ldloc;
            list[idx].operand = limbLocal;
            list[idx + 1].opcode = OpCodes.Nop;
            list[idx + 1].operand = null;
        }

        list[getLimbsIdx + 1].opcode = OpCodes.Ldarg_0;
        list[getLimbsIdx + 1].operand = null;
        list[getLimbsIdx + 2].opcode = OpCodes.Ldfld;
        list[getLimbsIdx + 2].operand = fLimbHealths;
        list[getLimbsIdx + 3].opcode = OpCodes.Ldloc;
        list[getLimbsIdx + 3].operand = limbLocal;
        list[getLimbsIdx + 4].opcode = OpCodes.Call;
        list[getLimbsIdx + 4].operand = closedFindLimb;
        for (int k = getLimbsIdx + 5; k <= fodIdx; k++)
        {
            list[k].opcode = OpCodes.Nop;
            list[k].operand = null;
        }

        return true;
    }

    public static void CopyWriteMsgBuffer(IWriteMessage msg, byte[] dst)
    {
        FastP2PForwards++;
        int len = dst.Length;
        if (len > 0)
        {
            Buffer.BlockCopy(msg.Buffer, 0, dst, 0, len);
        }
    }

    private static IEnumerable<CodeInstruction> Transpile_P2POwnerPeer_ForwardToServerProcess(
        IEnumerable<CodeInstruction> instructions)
    {
        MethodInfo? copyHelper = typeof(NetworkingOpt).GetMethod(
            nameof(CopyWriteMsgBuffer),
            BindingFlags.Public | BindingFlags.Static,
            null,
            new[] { typeof(IWriteMessage), typeof(byte[]) },
            null);
        MethodInfo? getBuf = typeof(IWriteMessage).GetProperty(nameof(IWriteMessage.Buffer))?.GetMethod;
        MethodInfo? getLen = typeof(IWriteMessage).GetProperty(nameof(IWriteMessage.LengthBytes))?.GetMethod;
        if (copyHelper == null || getBuf == null || getLen == null)
        {
            p2pForwardTranspilerApplied = false;
            return instructions;
        }

        var list = new List<CodeInstruction>(instructions);
        for (int i = 6; i + 3 < list.Count; i++)
        {
            if (list[i].opcode != OpCodes.Call
                || list[i].operand is not MethodInfo subMi
                || subMi.Name != nameof(RuntimeHelpers.GetSubArray)
                || subMi.DeclaringType != typeof(RuntimeHelpers))
            {
                continue;
            }

            if (list[i - 6].opcode != OpCodes.Ldarg_0
                || list[i - 5].opcode != OpCodes.Callvirt || !Equals(list[i - 5].operand, getBuf)
                || list[i - 4].opcode != OpCodes.Ldarg_0
                || list[i - 3].opcode != OpCodes.Callvirt || !Equals(list[i - 3].operand, getLen))
            {
                continue;
            }

            if (!IsAnyLdloc(list[i + 1])
                || list[i + 2].opcode != OpCodes.Call || list[i + 2].operand is not MethodInfo spanMi || spanMi.Name != nameof(MemoryExtensions.AsSpan)
                || list[i + 3].opcode != OpCodes.Call || list[i + 3].operand is not MethodInfo copyMi || copyMi.Name != nameof(MemoryExtensions.CopyTo))
            {
                continue;
            }

            OpCode dstLdOp = list[i + 1].opcode;
            object? dstLdOperand = list[i + 1].operand;

            // list[i - 6] remains Ldarg_0 (preserving any labels)
            list[i - 5].opcode = dstLdOp;
            list[i - 5].operand = dstLdOperand;
            list[i - 4].opcode = OpCodes.Call;
            list[i - 4].operand = copyHelper;
            for (int k = i - 3; k <= i + 3; k++)
            {
                list[k].opcode = OpCodes.Nop;
                list[k].operand = null;
            }

            p2pForwardTranspilerApplied = true;
            return list;
        }

        p2pForwardTranspilerApplied = false;
        return instructions;
    }

    public static void WriteCampaignNetFlagUpdateIds(IWriteMessage outmsg, MultiPlayerCampaign campaign)
    {
        FastCampaignFlagWrites++;
        MultiPlayerCampaign.NetFlags[] flags = cachedCampaignNetFlags
            ??= (MultiPlayerCampaign.NetFlags[])Enum.GetValues(typeof(MultiPlayerCampaign.NetFlags));
        for (int i = 0; i < flags.Length; i++)
        {
            outmsg.WriteUInt16(campaign.GetLastUpdateIdForFlag(flags[i]));
        }
    }

    private static IEnumerable<CodeInstruction> Transpile_GameClient_SendIngameUpdate(
        IEnumerable<CodeInstruction> instructions)
    {
        MethodInfo? writeFlagsHelper = typeof(NetworkingOpt).GetMethod(
            nameof(WriteCampaignNetFlagUpdateIds),
            BindingFlags.Public | BindingFlags.Static,
            null,
            new[] { typeof(IWriteMessage), typeof(MultiPlayerCampaign) },
            null);
        MethodInfo? getLastUpdateId = typeof(MultiPlayerCampaign).GetMethod(
            nameof(MultiPlayerCampaign.GetLastUpdateIdForFlag),
            BindingFlags.Public | BindingFlags.Instance,
            null,
            new[] { typeof(MultiPlayerCampaign.NetFlags) },
            null);
        MethodInfo? enumGetValues = typeof(Enum).GetMethod(
            nameof(Enum.GetValues),
            BindingFlags.Public | BindingFlags.Static,
            null,
            new[] { typeof(Type) },
            null);
        if (writeFlagsHelper == null || getLastUpdateId == null || enumGetValues == null)
        {
            sendIngameUpdateTranspilerApplied = false;
            return instructions;
        }

        var list = new List<CodeInstruction>(instructions);
        for (int i = 0; i + 20 < list.Count; i++)
        {
            if (list[i].opcode != OpCodes.Ldtoken
                || !Equals(list[i].operand, typeof(MultiPlayerCampaign.NetFlags)))
            {
                continue;
            }

            if (list[i + 2].opcode != OpCodes.Call || !Equals(list[i + 2].operand, enumGetValues)) { continue; }
            if (list[i + 3].opcode != OpCodes.Callvirt || list[i + 3].operand is not MethodInfo getEnumMi || getEnumMi.Name != nameof(Array.GetEnumerator))
            {
                continue;
            }

            int tryStartIdx = i + 5;
            if (!list[tryStartIdx].blocks.Exists(static b => b.blockType == ExceptionBlockType.BeginExceptionBlock))
            {
                continue;
            }

            int endIdx = -1;
            int finallyStartIdx = -1;
            int callFlagIdx = -1;
            bool nestedTry = false;

            for (int k = tryStartIdx + 1; k < Math.Min(list.Count, i + 40); k++)
            {
                if (list[k].blocks.Exists(static b => b.blockType == ExceptionBlockType.BeginExceptionBlock))
                {
                    nestedTry = true;
                    break;
                }
                if (finallyStartIdx < 0 && list[k].blocks.Exists(static b => b.blockType == ExceptionBlockType.BeginFinallyBlock))
                {
                    finallyStartIdx = k;
                }
                if (callFlagIdx < 0 && list[k].opcode == OpCodes.Callvirt && Equals(list[k].operand, getLastUpdateId))
                {
                    callFlagIdx = k;
                }
                if (list[k].opcode == OpCodes.Endfinally
                    && list[k].blocks.Exists(static b => b.blockType == ExceptionBlockType.EndExceptionBlock))
                {
                    endIdx = k;
                    break;
                }
            }

            if (nestedTry || endIdx < 0 || finallyStartIdx < 0 || callFlagIdx < tryStartIdx + 4 || callFlagIdx + 1 >= endIdx)
            {
                continue;
            }

            if (list[callFlagIdx + 1].opcode != OpCodes.Callvirt || !Equals(list[callFlagIdx + 1].operand, MWriteUInt16))
            {
                continue;
            }

            CodeInstruction outmsgLd = list[callFlagIdx - 3];
            CodeInstruction campaignLd = list[callFlagIdx - 2];
            if (!IsAnyLdloc(outmsgLd) || !IsAnyLdloc(campaignLd)) { continue; }

            OpCode outmsgOp = outmsgLd.opcode;
            object? outmsgOperand = outmsgLd.operand;
            OpCode campOp = campaignLd.opcode;
            object? campOperand = campaignLd.operand;

            // Remove only the inner try/finally exception block markers for the replaced foreach loop.
            RemoveOneExceptionBlock(list[tryStartIdx].blocks, ExceptionBlockType.BeginExceptionBlock);
            RemoveOneExceptionBlock(list[finallyStartIdx].blocks, ExceptionBlockType.BeginFinallyBlock);
            RemoveOneExceptionBlock(list[endIdx].blocks, ExceptionBlockType.EndExceptionBlock);

            list[i].opcode = outmsgOp;
            list[i].operand = outmsgOperand;
            list[i + 1].opcode = campOp;
            list[i + 1].operand = campOperand;
            list[i + 2].opcode = OpCodes.Call;
            list[i + 2].operand = writeFlagsHelper;
            for (int k = i + 3; k <= endIdx; k++)
            {
                list[k].opcode = OpCodes.Nop;
                list[k].operand = null;
            }

            sendIngameUpdateTranspilerApplied = true;
            return list;
        }

        sendIngameUpdateTranspilerApplied = false;
        return instructions;
    }

    private static void RemoveOneExceptionBlock(List<ExceptionBlock> blocks, ExceptionBlockType kind)
    {
        for (int i = blocks.Count - 1; i >= 0; i--)
        {
            if (blocks[i].blockType == kind)
            {
                blocks.RemoveAt(i);
                return;
            }
        }
    }

    private static bool IsAnyLdloc(CodeInstruction ins)
        => ins.opcode == OpCodes.Ldloc_0
            || ins.opcode == OpCodes.Ldloc_1
            || ins.opcode == OpCodes.Ldloc_2
            || ins.opcode == OpCodes.Ldloc_3
            || ins.opcode == OpCodes.Ldloc_S
            || ins.opcode == OpCodes.Ldloc;

    private static bool IsLdlocOperand(CodeInstruction ins, out object? localOperand)
    {
        if ((ins.opcode == OpCodes.Ldloc || ins.opcode == OpCodes.Ldloc_S) && ins.operand != null)
        {
            localOperand = ins.operand;
            return true;
        }
        localOperand = null;
        return false;
    }

    private static bool ReferencesLocal(CodeInstruction ins, object localOperand)
        => (ins.opcode == OpCodes.Ldloc
            || ins.opcode == OpCodes.Ldloc_S
            || ins.opcode == OpCodes.Ldloca
            || ins.opcode == OpCodes.Ldloca_S
            || ins.opcode == OpCodes.Stloc
            || ins.opcode == OpCodes.Stloc_S)
            && Equals(ins.operand, localOperand);

    private static bool IsLdlocMatching(CodeInstruction ins, object localOperand)
        => (ins.opcode == OpCodes.Ldloc || ins.opcode == OpCodes.Ldloc_S) && Equals(ins.operand, localOperand);

    private static bool IsStlocMatching(CodeInstruction ins, object localOperand)
        => (ins.opcode == OpCodes.Stloc || ins.opcode == OpCodes.Stloc_S) && Equals(ins.operand, localOperand);

    private sealed class LobbyToggleCache
    {
        public WeakReference<NetLobbyScreen>? ScreenRef;
        public WeakReference<GameClient>? ClientRef;
        public WeakReference<GameSession>? SessionRef;
        public bool SessionWasNull;
        public bool HasCampaignMap;
        public bool GameStarted;
        public bool IsOnGameScreen;
        public int PermissionsMask;
        public bool CampaignFrameVisible;
        public bool CampaignSetupFrameVisible;
        public int SubCount;
        public int ServerSubCount;
        public WeakReference<SubmarineInfo>? SelectedSubRef;
        public bool SelectedSubWasNull;
        public WeakReference<SubmarineInfo>? SelectedEnemySubRef;
        public bool SelectedEnemySubWasNull;
        public long ServerSettingsDigest;
        public bool AllowedToManageRound;
        public int LastGen;

        public bool MatchesCore(
            NetLobbyScreen screen,
            GameClient client,
            GameSession? session,
            bool hasCampaignMap,
            bool gameStarted,
            bool isOnGameScreen,
            int permissionsMask,
            bool campaignFrameVisible,
            bool campaignSetupFrameVisible)
        {
            return MatchesWeakRef(ScreenRef, false, screen)
                && MatchesWeakRef(ClientRef, false, client)
                && MatchesWeakRef(SessionRef, SessionWasNull, session)
                && HasCampaignMap == hasCampaignMap
                && GameStarted == gameStarted
                && IsOnGameScreen == isOnGameScreen
                && PermissionsMask == permissionsMask
                && CampaignFrameVisible == campaignFrameVisible
                && CampaignSetupFrameVisible == campaignSetupFrameVisible;
        }

        public bool MatchesLobbyDetails(NetLobbyScreen screen, GameClient client, GameSession? session, int gen)
        {
            int subCount = screen.SubList?.Content?.CountChildren ?? -1;
            int serverSubCount = client.ServerSubmarines.Count;
            return LastGen == gen
                && SubCount == subCount
                && ServerSubCount == serverSubCount
                && MatchesWeakRef(SelectedSubRef, SelectedSubWasNull, screen.SelectedSub)
                && MatchesWeakRef(SelectedEnemySubRef, SelectedEnemySubWasNull, screen.SelectedEnemySub)
                && ServerSettingsDigest == ComputeServerSettingsDigest(screen, client)
                && AllowedToManageRound == ComputeAllowedToManageRound(client, session);
        }

        public void Capture(NetLobbyScreen screen, GameClient client, GameSession? session, int gen)
        {
            SetWeakRef(ref ScreenRef, out _, screen);
            SetWeakRef(ref ClientRef, out _, client);
            SetWeakRef(ref SessionRef, out SessionWasNull, session);
            HasCampaignMap = session?.GameMode is CampaignMode cm && cm.Map != null;
            GameStarted = client.GameStarted;
            IsOnGameScreen = Screen.Selected == GameMain.GameScreen;
            PermissionsMask = (int)ClientPermissionsField(client);
            CampaignFrameVisible = screen.CampaignFrame?.Visible ?? false;
            CampaignSetupFrameVisible = screen.CampaignSetupFrame?.Visible ?? false;
            SubCount = screen.SubList?.Content?.CountChildren ?? -1;
            ServerSubCount = client.ServerSubmarines.Count;
            SetWeakRef(ref SelectedSubRef, out SelectedSubWasNull, screen.SelectedSub);
            SetWeakRef(ref SelectedEnemySubRef, out SelectedEnemySubWasNull, screen.SelectedEnemySub);
            ServerSettingsDigest = ComputeServerSettingsDigest(screen, client);
            AllowedToManageRound = ComputeAllowedToManageRound(client, session);
            LastGen = gen;
        }
    }

    private static void ResetLobbyToggleCache()
    {
        lobbyToggleCache = null;
    }

    private static void Post_BumpLobbyToggleGen()
    {
        unchecked { lobbyToggleGen++; }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool MatchesWeakRef<T>(WeakReference<T>? wr, bool wasNull, T? current) where T : class
    {
        if (current == null) { return wasNull; }
        return !wasNull && wr != null && wr.TryGetTarget(out T? cached) && ReferenceEquals(cached, current);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void SetWeakRef<T>(ref WeakReference<T>? wr, out bool wasNull, T? current) where T : class
    {
        if (current == null)
        {
            wasNull = true;
            wr?.SetTarget(null!);
            return;
        }
        wasNull = false;
        if (wr == null)
        {
            wr = new WeakReference<T>(current);
        }
        else
        {
            wr.SetTarget(current);
        }
    }

    private static long ComputeServerSettingsDigest(NetLobbyScreen lobby, GameClient client)
    {
        ServerSettings? settings = client.ServerSettings;
        unchecked
        {
            long h = 1469598103934665603L;
            int uiFlags = (client.IsServerOwner ? 8 : 0)
                | ((lobby.CampaignSetupUI?.LoadGameMenuVisible ?? false) ? 16 : 0)
                | (lobby.CampaignSetupUI != null ? 32 : 0);
            if (settings != null)
            {
                h = (h ^ BitConverter.SingleToInt32Bits(settings.TraitorProbability)) * 1099511628211L;
                h = (h ^ settings.TraitorDangerLevel) * 1099511628211L;
                h = (h ^ (int)settings.RespawnMode) * 1099511628211L;
                int flags = (settings.IronmanMode ? 1 : 0)
                    | (settings.AllowSubVoting ? 2 : 0)
                    | (settings.AllowModeVoting ? 4 : 0)
                    | uiFlags;
                h = (h ^ flags) * 1099511628211L;
                h = (h ^ settings.DisembarkPointAllowance) * 1099511628211L;
                h = (h ^ (int)settings.SubSelectionMode) * 1099511628211L;
                Identifier[]? coalPerks = settings.SelectedCoalitionPerks;
                if (coalPerks != null)
                {
                    h = (h ^ coalPerks.Length) * 1099511628211L;
                    for (int i = 0; i < coalPerks.Length; i++)
                    {
                        h = (h ^ coalPerks[i].GetHashCode()) * 1099511628211L;
                    }
                }
                Identifier[]? sepPerks = settings.SelectedSeparatistsPerks;
                if (sepPerks != null)
                {
                    h = (h ^ sepPerks.Length) * 1099511628211L;
                    for (int i = 0; i < sepPerks.Length; i++)
                    {
                        h = (h ^ sepPerks[i].GetHashCode()) * 1099511628211L;
                    }
                }
            }
            else
            {
                h = (h ^ uiFlags) * 1099511628211L;
            }
            h = (h ^ CampaignSettings.CurrentSettings.InitialMoney) * 1099511628211L;
            return h;
        }
    }

    private static bool ComputeAllowedToManageRound(GameClient client, GameSession? session)
    {
        if (client.HasPermission(ClientPermissions.ManageRound)
            || client.HasPermission(ClientPermissions.ManageCampaign)
            || client.IsServerOwner)
        {
            return true;
        }

        IReadOnlyList<Client> clients = client.ConnectedClients;
        int count = clients.Count;
        if (count == 1) { return true; }

        if (client.GameStarted)
        {
            bool someoneHasPerms = false;
            for (int i = 0; i < count; i++)
            {
                Client c = clients[i];
                if (c != null && (c.IsOwner || c.HasPermission(ClientPermissions.ManageRound)))
                {
                    someoneHasPerms = true;
                    break;
                }
            }
            if (!someoneHasPerms) { return true; }
            if (session != null && session.RoundDuration < 60.0f) { return false; }
            for (int i = 0; i < count; i++)
            {
                Client c = clients[i];
                if (c != null
                    && c.InGame
                    && c.Character is { IsIncapacitated: false, IsDead: false }
                    && (c.IsOwner || c.HasPermission(ClientPermissions.ManageRound)))
                {
                    return false;
                }
            }
            return true;
        }

        for (int i = 0; i < count; i++)
        {
            Client c = clients[i];
            if (c != null && (c.IsOwner || c.HasPermission(ClientPermissions.ManageRound)))
            {
                return false;
            }
        }
        return true;
    }

    private static bool Pre_NetLobbyScreen_ToggleCampaignMode(NetLobbyScreen __instance, bool enabled, out bool __state)
    {
        __state = false;
        if (!canFastLobbyToggle) { return true; }

        if (!enabled || __instance.SelectedMode != GameModePreset.MultiPlayerCampaign)
        {
            lobbyToggleCache = null;
            return true;
        }

        GameClient? client = GameMain.Client;
        LobbyToggleCache? cache = lobbyToggleCache;
        if (client == null || cache == null)
        {
            return true;
        }

        GameSession? session = GameMain.GameSession;
        bool hasCampaignMap = session?.GameMode is CampaignMode cm && cm.Map != null;
        bool gameStarted = client.GameStarted;
        bool isOnGameScreen = Screen.Selected == GameMain.GameScreen;
        int permissionsMask = (int)ClientPermissionsField(client);
        bool campaignFrameVisible = __instance.CampaignFrame?.Visible ?? false;
        bool campaignSetupFrameVisible = __instance.CampaignSetupFrame?.Visible ?? false;

        if (!cache.MatchesCore(
            __instance,
            client,
            session,
            hasCampaignMap,
            gameStarted,
            isOnGameScreen,
            permissionsMask,
            campaignFrameVisible,
            campaignSetupFrameVisible))
        {
            return true;
        }

        if ((isOnGameScreen && gameStarted) || cache.MatchesLobbyDetails(__instance, client, session, lobbyToggleGen))
        {
            client.UpdateLogButtonPermissions();
            FastLobbyToggleSkips++;
            __state = true;
            return false;
        }

        return true;
    }

    private static void Post_NetLobbyScreen_ToggleCampaignMode(NetLobbyScreen __instance, bool enabled, bool __state)
    {
        if (__state) { return; }
        if (!canFastLobbyToggle || !enabled || __instance.SelectedMode != GameModePreset.MultiPlayerCampaign)
        {
            lobbyToggleCache = null;
            return;
        }

        GameClient? client = GameMain.Client;
        if (client == null)
        {
            lobbyToggleCache = null;
            return;
        }

        (lobbyToggleCache ??= new LobbyToggleCache()).Capture(__instance, client, GameMain.GameSession, lobbyToggleGen);
    }

    private sealed class PooledSegmentReadMsg : IReadMessage
    {
        internal IReadMessage? UnderlyingMsg;
        internal int Offset;
        internal int LengthBitsValue;

        internal void Reset(IReadMessage underlying, int offset, int lengthBits)
        {
            UnderlyingMsg = underlying;
            Offset = offset;
            LengthBitsValue = lengthBits;
            if (offset + lengthBits >= underlying.LengthBits)
            {
                throw new Exception(
                    $"Segment table is corrupt, segment length is invalid: {offset} + {lengthBits} >= {underlying.LengthBits}");
            }
        }

        internal void Clear()
        {
            UnderlyingMsg = null;
            Offset = 0;
            LengthBitsValue = 0;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void Check()
        {
            int pos = UnderlyingMsg!.BitPosition - Offset;
            if (pos > LengthBitsValue)
            {
                ThrowOverread(pos);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void ThrowOverread(int pos)
        {
            throw new Exception($"Tried to read too much data from segment (length in bits: {LengthBitsValue}, bit position: {pos}).");
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private TRead Check<TRead>(TRead v)
        {
            Check();
            return v;
        }

        public bool ReadBoolean() => Check(UnderlyingMsg!.ReadBoolean());
        public void ReadPadBits() { Check(); UnderlyingMsg!.ReadPadBits(); }
        public byte ReadByte() => Check(UnderlyingMsg!.ReadByte());
        public byte PeekByte() => Check(UnderlyingMsg!.PeekByte());
        public ushort ReadUInt16() => Check(UnderlyingMsg!.ReadUInt16());
        public short ReadInt16() => Check(UnderlyingMsg!.ReadInt16());
        public uint ReadUInt32() => Check(UnderlyingMsg!.ReadUInt32());
        public int ReadInt32() => Check(UnderlyingMsg!.ReadInt32());
        public ulong ReadUInt64() => Check(UnderlyingMsg!.ReadUInt64());
        public long ReadInt64() => Check(UnderlyingMsg!.ReadInt64());
        public float ReadSingle() => Check(UnderlyingMsg!.ReadSingle());
        public double ReadDouble() => Check(UnderlyingMsg!.ReadDouble());
        public uint ReadVariableUInt32() => Check(UnderlyingMsg!.ReadVariableUInt32());
        public string ReadString() => Check(UnderlyingMsg!.ReadString());
        public Identifier ReadIdentifier() => Check(UnderlyingMsg!.ReadIdentifier());
        public Color ReadColorR8G8B8() => Check(UnderlyingMsg!.ReadColorR8G8B8());
        public Color ReadColorR8G8B8A8() => Check(UnderlyingMsg!.ReadColorR8G8B8A8());
        public int ReadRangedInteger(int min, int max) => Check(UnderlyingMsg!.ReadRangedInteger(min, max));
        public float ReadRangedSingle(float min, float max, int bitCount) => Check(UnderlyingMsg!.ReadRangedSingle(min, max, bitCount));
        public byte[] ReadBytes(int numberOfBytes) => Check(UnderlyingMsg!.ReadBytes(numberOfBytes));

        public int BitPosition
        {
            get => UnderlyingMsg!.BitPosition - Offset;
            set => Check(UnderlyingMsg!.BitPosition = value + Offset);
        }

        public int BytePosition => BitPosition / 8;
        public byte[] Buffer => UnderlyingMsg!.Buffer;

        public int LengthBits
        {
            get => LengthBitsValue;
            set => throw new InvalidOperationException("Cannot resize SegmentReadMsg");
        }

        public int LengthBytes => LengthBitsValue / 8;
        public NetworkConnection Sender => UnderlyingMsg!.Sender;
    }

    private static bool BuildReadIngameHelpers(Assembly baroAsm)
    {
        Type? ceemType = baroAsm.GetType("Barotrauma.Networking.ClientEntityEventManager");
        FieldInfo? fEem = typeof(GameClient).GetField("EntityEventManager", AF);
        if (ceemType == null || fEem == null || fEem.FieldType != ceemType) { return false; }

        MethodInfo? mEemRead = ceemType.GetMethod(
            "Read",
            AF,
            null,
            new[] { typeof(ServerNetSegment), typeof(IReadMessage), typeof(float) },
            null);
        if (mEemRead == null || mEemRead.ReturnType != typeof(bool)) { return false; }

        var dmEem = new DynamicMethod(
            "BaroTurbo_ClientEemRead",
            typeof(bool),
            new[] { typeof(GameClient), typeof(ServerNetSegment), typeof(IReadMessage), typeof(float) },
            typeof(GameClient),
            skipVisibility: true);
        {
            ILGenerator il = dmEem.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldfld, fEem);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ldarg_2);
            il.Emit(OpCodes.Ldarg_3);
            il.Emit(OpCodes.Callvirt, mEemRead);
            il.Emit(OpCodes.Ret);
        }
        callClientEntityEventManagerRead = (Func<GameClient, ServerNetSegment, IReadMessage, float, bool>)
            dmEem.CreateDelegate(typeof(Func<GameClient, ServerNetSegment, IReadMessage, float, bool>));

        Type? ipsType = baroAsm.GetType("Barotrauma.Networking.IServerPositionSync");
        if (ipsType == null || !ipsType.IsInterface) { return false; }

        MethodInfo? mReadPos = ipsType.GetMethod(
            "ClientReadPosition",
            AF,
            null,
            new[] { typeof(IReadMessage), typeof(float) },
            null);
        if (mReadPos == null || mReadPos.ReturnType != typeof(void)) { return false; }

        var dmIsPos = new DynamicMethod(
            "BaroTurbo_IsServerPosSync",
            typeof(bool),
            new[] { typeof(Entity) },
            typeof(GameClient),
            skipVisibility: true);
        {
            ILGenerator il = dmIsPos.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Isinst, ipsType);
            il.Emit(OpCodes.Ldnull);
            il.Emit(OpCodes.Cgt_Un);
            il.Emit(OpCodes.Ret);
        }
        isServerPositionSyncCheck = (Func<Entity, bool>)dmIsPos.CreateDelegate(typeof(Func<Entity, bool>));

        var dmReadPos = new DynamicMethod(
            "BaroTurbo_ClientReadPosition",
            typeof(void),
            new[] { typeof(Entity), typeof(IReadMessage), typeof(float) },
            typeof(GameClient),
            skipVisibility: true);
        {
            ILGenerator il = dmReadPos.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Castclass, ipsType);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ldarg_2);
            il.Emit(OpCodes.Callvirt, mReadPos);
            il.Emit(OpCodes.Ret);
        }
        callClientReadPosition = (Action<Entity, IReadMessage, float>)dmReadPos.CreateDelegate(typeof(Action<Entity, IReadMessage, float>));

        Type? ephType = baroAsm.GetType("Barotrauma.Networking.EntityPositionHeader");
        if (ephType == null || !ephType.IsValueType || !typeof(INetSerializableStruct).IsAssignableFrom(ephType)) { return false; }

        PropertyInfo? pIsItem = ephType.GetProperty("IsItem", AF);
        PropertyInfo? pPrefabId = ephType.GetProperty("PrefabUintIdentifier", AF);
        PropertyInfo? pEntityId = ephType.GetProperty("EntityId", AF);
        MethodInfo? mReadOpen = typeof(INetSerializableStruct).GetMethod(nameof(INetSerializableStruct.Read), BindingFlags.Public | BindingFlags.Static);
        if (pIsItem?.GetMethod == null || pIsItem.PropertyType != typeof(bool)
            || pPrefabId?.GetMethod == null || pPrefabId.PropertyType != typeof(uint)
            || pEntityId?.GetMethod == null || pEntityId.PropertyType != typeof(ushort)
            || mReadOpen == null)
        {
            return false;
        }

        MethodInfo mReadEph = mReadOpen.MakeGenericMethod(ephType);
        var dmReadEph = new DynamicMethod(
            "BaroTurbo_ReadEntityPosHeader",
            typeof(void),
            new[] { typeof(IReadMessage), typeof(bool).MakeByRefType(), typeof(uint).MakeByRefType(), typeof(ushort).MakeByRefType() },
            typeof(GameClient),
            skipVisibility: true);
        {
            ILGenerator il = dmReadEph.GetILGenerator();
            LocalBuilder locHdr = il.DeclareLocal(ephType);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Call, mReadEph);
            il.Emit(OpCodes.Stloc, locHdr);

            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ldloca, locHdr);
            il.Emit(OpCodes.Call, pIsItem.GetMethod);
            il.Emit(OpCodes.Stind_I1);

            il.Emit(OpCodes.Ldarg_2);
            il.Emit(OpCodes.Ldloca, locHdr);
            il.Emit(OpCodes.Call, pPrefabId.GetMethod);
            il.Emit(OpCodes.Stind_I4);

            il.Emit(OpCodes.Ldarg_3);
            il.Emit(OpCodes.Ldloca, locHdr);
            il.Emit(OpCodes.Call, pEntityId.GetMethod);
            il.Emit(OpCodes.Stind_I2);
            il.Emit(OpCodes.Ret);
        }
        fallbackReadEntityPositionHeader = (ReadEntityPositionHeaderDelegate)dmReadEph.CreateDelegate(typeof(ReadEntityPositionHeaderDelegate));

        List<MemberPlan>? ephMembers = DiscoverMembers(ephType);
        canFastDecodePosHeader = ephMembers != null
            && ephMembers.Count == 3
            && ephMembers[0].Member.Name == "IsItem" && ephMembers[0].MemberType == typeof(bool)
            && ephMembers[1].Member.Name == "PrefabUintIdentifier" && ephMembers[1].MemberType == typeof(uint)
            && ephMembers[2].Member.Name == "EntityId" && ephMembers[2].MemberType == typeof(ushort);

        canFastDecodeServerSeg = false;
        Array segVals = Enum.GetValues(typeof(ServerNetSegment));
        if (segVals.Length > 0 && segVals.Length <= 128)
        {
            int min = int.MaxValue;
            int max = int.MinValue;
            var seen = new HashSet<int>(segVals.Length);
            for (int i = 0; i < segVals.Length; i++)
            {
                int v = Convert.ToInt32(segVals.GetValue(i)!);
                seen.Add(v);
                if (v < min) { min = v; }
                if (v > max) { max = v; }
            }
            int bits = BitsToHoldUInt((uint)(max - min));
            List<MemberPlan>? segMembers = DiscoverMembers(typeof(Segment<ServerNetSegment>));
            if (min == 0
                && seen.Count == max + 1
                && bits <= 7
                && segMembers != null
                && segMembers.Count == 2
                && segMembers[0].Member.Name == "Identifier" && segMembers[0].MemberType == typeof(ServerNetSegment)
                && segMembers[1].Member.Name == "Pointer" && segMembers[1].MemberType == typeof(int)
                && segMembers[1].Attribute.MinValueInt == int.MinValue
                && segMembers[1].Attribute.MaxValueInt == int.MaxValue)
            {
                serverSegMaxValue = max;
                serverSegBitMask = (1 << bits) - 1;
                canFastDecodeServerSeg = true;
            }
        }

        Type? dcType = baroAsm.GetType("Barotrauma.DebugConsole");
        if (dcType != null)
        {
            MethodInfo? mThrow = dcType.GetMethod(
                "ThrowError",
                AF,
                null,
                new[] { typeof(string), typeof(Exception), typeof(ContentPackage), typeof(Assembly), typeof(bool), typeof(bool) },
                null);
            if (mThrow != null && mThrow.ReturnType == typeof(void))
            {
                var dmThrow = new DynamicMethod("BaroTurbo_DcThrowError", typeof(void), new[] { typeof(string) }, dcType, skipVisibility: true);
                ILGenerator il = dmThrow.GetILGenerator();
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldnull);
                il.Emit(OpCodes.Ldnull);
                il.Emit(OpCodes.Ldnull);
                il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Call, mThrow);
                il.Emit(OpCodes.Ret);
                debugConsoleThrowError = (Action<string>)dmThrow.CreateDelegate(typeof(Action<string>));
            }

            MethodInfo? mWarn = dcType.GetMethod(
                "AddWarning",
                AF,
                null,
                new[] { typeof(string), typeof(ContentPackage), typeof(Assembly) },
                null);
            if (mWarn != null && mWarn.ReturnType == typeof(void))
            {
                var dmWarn = new DynamicMethod("BaroTurbo_DcAddWarning", typeof(void), new[] { typeof(string) }, dcType, skipVisibility: true);
                ILGenerator il = dmWarn.GetILGenerator();
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldnull);
                il.Emit(OpCodes.Ldnull);
                il.Emit(OpCodes.Call, mWarn);
                il.Emit(OpCodes.Ret);
                debugConsoleAddWarning = (Action<string>)dmWarn.CreateDelegate(typeof(Action<string>));
            }

            FieldInfo? fMsgs = dcType.GetField("Messages", AF);
            if (fMsgs != null && fMsgs.IsStatic && fMsgs.FieldType == typeof(List<ColoredText>))
            {
                var dmMsgs = new DynamicMethod("BaroTurbo_DcMessages", typeof(List<ColoredText>), Type.EmptyTypes, dcType, skipVisibility: true);
                ILGenerator il = dmMsgs.GetILGenerator();
                il.Emit(OpCodes.Ldsfld, fMsgs);
                il.Emit(OpCodes.Ret);
                getDebugConsoleMessages = (Func<List<ColoredText>?>)dmMsgs.CreateDelegate(typeof(Func<List<ColoredText>?>));
            }
        }

        Type? gamType = baroAsm.GetType("Barotrauma.GameAnalyticsManager");
        Type? errSevType = gamType?.GetNestedType("ErrorSeverity", AF);
        if (gamType != null && errSevType != null && errSevType.IsEnum)
        {
            MethodInfo? mAddErr = gamType.GetMethod(
                "AddErrorEventOnce",
                AF,
                null,
                new[] { typeof(string), errSevType, typeof(string) },
                null);
            if (mAddErr != null && mAddErr.ReturnType == typeof(void) && Enum.TryParse(errSevType, "Critical", out object? critObj) && critObj != null)
            {
                int critVal = Convert.ToInt32(critObj);
                var dmGam = new DynamicMethod("BaroTurbo_GamAddErrCritical", typeof(void), new[] { typeof(string), typeof(string) }, gamType, skipVisibility: true);
                ILGenerator il = dmGam.GetILGenerator();
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldc_I4, critVal);
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Call, mAddErr);
                il.Emit(OpCodes.Ret);
                reportAnalyticsCriticalError = (Action<string, string>)dmGam.CreateDelegate(typeof(Action<string, string>));
            }
        }

        return true;
    }

    private static bool Pre_GameClient_ReadIngameUpdate(GameClient __instance, IReadMessage inc)
    {
        if (!canFastReadIngame) { return true; }

        FastReadIngameUpdates++;
        List<IServerSerializable> debugEntityList = ClientDebugEntityList(__instance);
        debugEntityList.Clear();

        float sendingTime = inc.ReadSingle() - 0.0f;
        ClientSetEndRoundTimeRemaining(__instance, inc.ReadSingle());
        float serverRoundDuration = inc.ReadSingle();
        if (__instance.GameStarted && GameMain.GameSession != null)
        {
            GameMain.GameSession.RoundDuration = serverRoundDuration;
        }

        int pointerLocation = inc.BitPosition;
        int tablePointer = inc.ReadInt32();
        int tableLocation = pointerLocation + tablePointer;
        int returnPosition = inc.BitPosition;

        inc.BitPosition = tableLocation;
        int numSegments = inc.ReadUInt16();

        Segment<ServerNetSegment>[]? segBuf = tlsServerSegments;
        tlsServerSegments = null;
        if (segBuf == null || segBuf.Length < numSegments)
        {
            int cap = numSegments <= 32 ? 32 : numSegments;
            segBuf = new Segment<ServerNetSegment>[cap];
        }

        PooledSegmentReadMsg segMsg = tlsServerSegMsg ?? new PooledSegmentReadMsg();
        tlsServerSegMsg = null;

        int exitLocation = returnPosition;
        bool hasExitLocation = false;
        try
        {
            int maxVal = serverSegMaxValue;
            int mask = serverSegBitMask;
            bool fastSeg = canFastDecodeServerSeg;
            for (int i = 0; i < numSegments; i++)
            {
                if (fastSeg && inc.BitPosition + 40 <= inc.LengthBits)
                {
                    int segStart = inc.BitPosition;
                    byte bf = inc.ReadByte();
                    if ((bf & 0x80) != 0)
                    {
                        int enumVal = bf & mask;
                        if ((uint)enumVal <= (uint)maxVal)
                        {
                            int ptr = inc.ReadInt32();
                            segBuf[i] = new Segment<ServerNetSegment>((ServerNetSegment)enumVal, ptr);
                            continue;
                        }
                    }
                    inc.BitPosition = segStart;
                }
                segBuf[i] = INetSerializableStruct.Read<Segment<ServerNetSegment>>(inc);
            }

            exitLocation = inc.BitPosition;
            hasExitLocation = true;
            inc.BitPosition = returnPosition;

            bool fastHdr = canFastDecodePosHeader;
            for (int i = 0; i < numSegments; i++)
            {
                Segment<ServerNetSegment> segment = segBuf[i];
                int segOffset = pointerLocation + segment.Pointer;
                int segLenBits = (i < numSegments - 1 ? segBuf[i + 1].Pointer : tablePointer) - segment.Pointer;
                inc.BitPosition = segOffset;

                try
                {
                    segMsg.Reset(inc, segOffset, segLenBits);
                    switch (segment.Identifier)
                    {
                        case ServerNetSegment.SyncIds:
                            ClientLastSentChatMsgId(__instance) = segMsg.ReadUInt16();
                            __instance.LastSentEntityEventID = segMsg.ReadUInt16();
                            bool campaignUpdated = segMsg.ReadBoolean();
                            segMsg.ReadPadBits();
                            if (campaignUpdated)
                            {
                                MultiPlayerCampaign.ClientRead(segMsg);
                            }
                            else if (GameMain.NetLobbyScreen.SelectedMode != GameModePreset.MultiPlayerCampaign)
                            {
                                GameMain.NetLobbyScreen.SetCampaignCharacterInfo(null);
                            }
                            break;

                        case ServerNetSegment.EntityPosition:
                            segMsg.ReadPadBits();
                            uint msgLength = segMsg.ReadVariableUInt32();
                            int msgEndPos = (int)(segMsg.BitPosition + msgLength * 8);

                            bool isItem;
                            uint prefabUintId;
                            ushort entityId;
                            if (fastHdr && segMsg.BitPosition + 56 <= segMsg.LengthBits)
                            {
                                int hdrStart = segMsg.BitPosition;
                                byte bf = segMsg.ReadByte();
                                if ((bf & 0x80) != 0)
                                {
                                    isItem = (bf & 1) != 0;
                                    prefabUintId = segMsg.ReadUInt32();
                                    entityId = segMsg.ReadUInt16();
                                }
                                else
                                {
                                    segMsg.BitPosition = hdrStart;
                                    fallbackReadEntityPositionHeader!(segMsg, out isItem, out prefabUintId, out entityId);
                                }
                            }
                            else
                            {
                                fallbackReadEntityPositionHeader!(segMsg, out isItem, out prefabUintId, out entityId);
                            }

                            Entity? rawEntity = Entity.FindEntityByID(entityId);
                            Entity? entity = rawEntity != null && isServerPositionSyncCheck!(rawEntity) ? rawEntity : null;
                            if (msgEndPos > segMsg.LengthBits)
                            {
                                string err = $"Error while reading a position update for the entity \"({entity?.ToString() ?? "null"})\". Message length exceeds the size of the buffer.";
                                if (debugConsoleThrowError != null) { debugConsoleThrowError(err); }
                                else { BaroTurboPlugin.LogWarning(err); }
                                goto BreakReading;
                            }

                            debugEntityList.Add((IServerSerializable?)entity!);
                            if (entity != null)
                            {
                                if ((entity is Item) != isItem)
                                {
                                    string clientEntityInfo = entity is Item mismatchedItem
                                        ? $"{mismatchedItem.Prefab.Identifier} ({mismatchedItem.ID}, in {mismatchedItem.ParentInventory?.Owner?.ToString() ?? "no inventory"}, sub {mismatchedItem.Submarine?.Info?.Name ?? "null"})"
                                        : entity.ToString()!;
                                    string warn = $"Received a potentially invalid ENTITY_POSITION message. Entity type does not match (server entity is {(isItem ? "an item" : "not an item")}, client entity is {clientEntityInfo}). Ignoring the message...";
                                    if (debugConsoleAddWarning != null) { debugConsoleAddWarning(warn); }
                                    else { BaroTurboPlugin.LogWarning(warn); }
                                }
                                else if (entity is MapEntity me && me.Prefab.UintIdentifier != prefabUintId)
                                {
                                    string serverName = "[not found]";
                                    foreach (MapEntityPrefab p in MapEntityPrefab.List)
                                    {
                                        if (p.UintIdentifier == prefabUintId)
                                        {
                                            serverName = p.Identifier.Value;
                                            break;
                                        }
                                    }
                                    string warn = $"Received a potentially invalid ENTITY_POSITION message.Entity identifier does not match (server entity is {serverName}, client entity is {me.Prefab.Identifier}). Ignoring the message...";
                                    if (debugConsoleAddWarning != null) { debugConsoleAddWarning(warn); }
                                    else { BaroTurboPlugin.LogWarning(warn); }
                                }
                                else
                                {
                                    callClientReadPosition!(entity, segMsg, sendingTime);
                                }
                            }

                            segMsg.BitPosition = msgEndPos;
                            segMsg.ReadPadBits();
                            break;

                        case ServerNetSegment.ClientList:
                            ClientReadClientList(__instance, segMsg);
                            break;

                        case ServerNetSegment.EntityEvent:
                        case ServerNetSegment.EntityEventInitial:
                            if (!callClientEntityEventManagerRead!(__instance, segment.Identifier, segMsg, sendingTime))
                            {
                                goto BreakReading;
                            }
                            break;

                        case ServerNetSegment.ChatMessage:
                            ChatMessage.ClientRead(segMsg);
                            break;

                        default:
                            throw new Exception($"Unknown segment \"{segment.Identifier}\"!)");
                    }
                }
                catch (Exception ex)
                {
                    HandleReadIngameException(inc, segBuf, i, debugEntityList, ex);
                }
            }

            BreakReading:;
        }
        finally
        {
            if (hasExitLocation)
            {
                inc.BitPosition = exitLocation;
            }
            segMsg.Clear();
            if (tlsServerSegMsg == null)
            {
                tlsServerSegMsg = segMsg;
            }
            if (tlsServerSegments == null && segBuf.Length <= 256)
            {
                tlsServerSegments = segBuf;
            }
        }

        return false;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void HandleReadIngameException(
        IReadMessage inc,
        Segment<ServerNetSegment>[] segBuf,
        int errIdx,
        List<IServerSerializable> debugEntityList,
        Exception ex)
    {
        Segment<ServerNetSegment> segment = segBuf[errIdx];
        var prevSegments = new Segment<ServerNetSegment>[errIdx];
        if (errIdx > 0)
        {
            Array.Copy(segBuf, 0, prevSegments, 0, errIdx);
        }

        var errorLines = new List<string>
        {
            ex.Message,
            "Message length: " + inc.LengthBits + " (" + inc.LengthBytes + " bytes)",
            "Read position: " + inc.BitPosition,
            $"Segment with error: {segment}"
        };
        if (prevSegments.Length > 0)
        {
            errorLines.Add("Prev segments: " + string.Join(", ", prevSegments));
            errorLines.Add(" ");
        }
        errorLines.Add((ex.StackTrace ?? string.Empty).CleanupStackTrace());
        errorLines.Add(" ");

        bool hasEntitySeg = segment.Identifier is ServerNetSegment.EntityPosition or ServerNetSegment.EntityEvent or ServerNetSegment.EntityEventInitial;
        if (!hasEntitySeg)
        {
            for (int k = 0; k < prevSegments.Length; k++)
            {
                if (prevSegments[k].Identifier is ServerNetSegment.EntityPosition or ServerNetSegment.EntityEvent or ServerNetSegment.EntityEventInitial)
                {
                    hasEntitySeg = true;
                    break;
                }
            }
        }
        if (hasEntitySeg)
        {
            for (int k = 0; k < debugEntityList.Count; k++)
            {
                IServerSerializable? ent = debugEntityList[k];
                if (ent == null)
                {
                    errorLines.Add(" - NULL");
                    continue;
                }
                Entity? e = ent as Entity;
                errorLines.Add(" - " + e?.ToString());
            }
        }

        errorLines.Add("Last console messages:");
        List<ColoredText>? messages = getDebugConsoleMessages?.Invoke();
        if (messages != null)
        {
            for (int k = messages.Count - 1; k > Math.Max(0, messages.Count - 20); k--)
            {
                errorLines.Add("[" + messages[k].Time + "] " + messages[k].Text);
            }
        }

        reportAnalyticsCriticalError?.Invoke("GameClient.ReadInGameUpdate", string.Join("\n", errorLines));

        throw new Exception(
            $"Exception thrown while reading a message of the type \"{segment.Identifier}\" at position {segment.Pointer}."
            + (prevSegments.Length > 0 ? $" Previous segments: {string.Join(", ", prevSegments)}" : ""),
            ex);
    }

    private static int TryReplaceEnumGetValuesLength(List<CodeInstruction> list, Type enumType, int cachedCount)
    {
        MethodInfo? getTypeFromHandle = typeof(Type).GetMethod(
            nameof(Type.GetTypeFromHandle),
            BindingFlags.Public | BindingFlags.Static,
            null,
            new[] { typeof(RuntimeTypeHandle) },
            null);
        MethodInfo? enumGetValues = typeof(Enum).GetMethod(
            nameof(Enum.GetValues),
            BindingFlags.Public | BindingFlags.Static,
            null,
            new[] { typeof(Type) },
            null);
        MethodInfo? arrGetLength = typeof(Array).GetProperty(nameof(Array.Length))?.GetMethod;
        if (getTypeFromHandle == null || enumGetValues == null || arrGetLength == null)
        {
            return 0;
        }

        int replaced = 0;
        for (int i = 0; i + 3 < list.Count; i++)
        {
            if (list[i].opcode == OpCodes.Ldtoken && Equals(list[i].operand, enumType)
                && list[i + 1].opcode == OpCodes.Call && Equals(list[i + 1].operand, getTypeFromHandle)
                && list[i + 2].opcode == OpCodes.Call && Equals(list[i + 2].operand, enumGetValues)
                && (list[i + 3].opcode == OpCodes.Callvirt || list[i + 3].opcode == OpCodes.Call)
                && Equals(list[i + 3].operand, arrGetLength))
            {
                list[i].opcode = OpCodes.Ldc_I4;
                list[i].operand = cachedCount;
                list[i + 1].opcode = OpCodes.Nop;
                list[i + 1].operand = null;
                list[i + 2].opcode = OpCodes.Nop;
                list[i + 2].operand = null;
                list[i + 3].opcode = OpCodes.Nop;
                list[i + 3].operand = null;
                replaced++;
            }
        }
        return replaced;
    }

    private static IEnumerable<CodeInstruction> Transpile_Item_ClientEventRead(
        IEnumerable<CodeInstruction> instructions)
    {
        var list = new List<CodeInstruction>(instructions);
        int replaced = TryReplaceEnumGetValuesLength(list, typeof(ActionType), cachedActionTypeCount);
        if (replaced > 0)
        {
            itemClientEventReadTranspilerApplied = true;
            return list;
        }

        itemClientEventReadTranspilerApplied = false;
        return instructions;
    }

    private static IEnumerable<CodeInstruction> Transpile_Character_ReadStatus(
        IEnumerable<CodeInstruction> instructions,
        ILGenerator il)
    {
        var list = new List<CodeInstruction>(instructions);
        int changes = TryReplaceEnumGetValuesLength(list, typeof(CauseOfDeathType), cachedCauseOfDeathTypeCount);

        if (afflictionPrefabsRawDict != null)
        {
            FieldInfo? prefabsField = typeof(AfflictionPrefab).GetField(nameof(AfflictionPrefab.Prefabs), BindingFlags.Public | BindingFlags.Static);
            MethodInfo? findMethod = typeof(PrefabCollection<AfflictionPrefab>).GetMethod(
                nameof(PrefabCollection<AfflictionPrefab>.Find),
                BindingFlags.Public | BindingFlags.Instance,
                null,
                new[] { typeof(Predicate<AfflictionPrefab>) },
                null);
            MethodInfo? helperMethod = typeof(NetworkingOpt).GetMethod(
                nameof(FindAfflictionPrefabByUintId),
                BindingFlags.Public | BindingFlags.Static,
                null,
                new[] { typeof(uint) },
                null);

            if (prefabsField != null && findMethod != null && helperMethod != null)
            {
                for (int i = 4; i + 4 < list.Count; i++)
                {
                    if (list[i].opcode != OpCodes.Ldsfld || !Equals(list[i].operand, prefabsField)) { continue; }
                    if (list[i + 4].opcode != OpCodes.Callvirt || !Equals(list[i + 4].operand, findMethod)) { continue; }
                    if (list[i - 1].opcode != OpCodes.Stfld
                        || list[i - 1].operand is not FieldInfo idField
                        || idField.FieldType != typeof(uint)
                        || !idField.Name.Equals("afflictionId", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (!IsLdlocOperand(list[i - 4], out object? dcLocal) || dcLocal == null) { continue; }
                    if (!IsLdlocMatching(list[i + 1], dcLocal)) { continue; }

                    int dcNewIdx = -1;
                    for (int k = i - 5; k >= Math.Max(0, i - 10); k--)
                    {
                        if (list[k].opcode == OpCodes.Newobj
                            && list[k].operand is ConstructorInfo ctor
                            && ctor.DeclaringType == idField.DeclaringType
                            && k + 1 < list.Count
                            && IsStlocMatching(list[k + 1], dcLocal))
                        {
                            dcNewIdx = k;
                            break;
                        }
                    }
                    if (dcNewIdx < 0) { continue; }

                    int errLdIdx = -1;
                    bool errIsAddr = false;
                    for (int k = i + 5; k + 1 < Math.Min(list.Count, i + 25); k++)
                    {
                        if (IsLdlocMatching(list[k], dcLocal)
                            && (list[k + 1].opcode == OpCodes.Ldfld || list[k + 1].opcode == OpCodes.Ldflda)
                            && Equals(list[k + 1].operand, idField))
                        {
                            errLdIdx = k;
                            errIsAddr = list[k + 1].opcode == OpCodes.Ldflda;
                            break;
                        }
                    }
                    if (errLdIdx < 0) { continue; }

                    bool extraRef = false;
                    for (int k = 0; k < list.Count; k++)
                    {
                        if (k == dcNewIdx + 1 || k == i - 4 || k == i + 1 || k == errLdIdx) { continue; }
                        if (ReferencesLocal(list[k], dcLocal)) { extraRef = true; break; }
                    }
                    if (extraRef) { continue; }

                    LocalBuilder uintLocal = il.DeclareLocal(typeof(uint));

                    list[dcNewIdx].opcode = OpCodes.Nop;
                    list[dcNewIdx].operand = null;
                    list[dcNewIdx + 1].opcode = OpCodes.Nop;
                    list[dcNewIdx + 1].operand = null;

                    list[i - 4].opcode = OpCodes.Nop;
                    list[i - 4].operand = null;

                    list[i - 1].opcode = OpCodes.Stloc;
                    list[i - 1].operand = uintLocal;

                    list[i].opcode = OpCodes.Ldloc;
                    list[i].operand = uintLocal;
                    list[i + 1].opcode = OpCodes.Call;
                    list[i + 1].operand = helperMethod;
                    list[i + 2].opcode = OpCodes.Nop;
                    list[i + 2].operand = null;
                    list[i + 3].opcode = OpCodes.Nop;
                    list[i + 3].operand = null;
                    list[i + 4].opcode = OpCodes.Nop;
                    list[i + 4].operand = null;

                    list[errLdIdx].opcode = errIsAddr ? OpCodes.Ldloca : OpCodes.Ldloc;
                    list[errLdIdx].operand = uintLocal;
                    list[errLdIdx + 1].opcode = OpCodes.Nop;
                    list[errLdIdx + 1].operand = null;

                    changes++;
                    break;
                }
            }
        }

        if (changes > 0)
        {
            charReadStatusTranspilerApplied = true;
            return list;
        }

        charReadStatusTranspilerApplied = false;
        return instructions;
    }

    public static string ReadOrSkipCampaignMapSeed(IReadMessage msg, byte campaignID)
    {
        if (GameMain.GameSession?.GameMode is MultiPlayerCampaign existing && existing.CampaignID == campaignID)
        {
            int savedPos = msg.BitPosition;
            uint byteLenU = msg.ReadVariableUInt32();
            int byteLen = (int)byteLenU;
            if (byteLen <= 0)
            {
                return string.Empty;
            }
            int curPos = msg.BitPosition;
            long advanceBits = (long)byteLen * 8L;
            if (curPos >= 0 && curPos + advanceBits <= msg.LengthBits)
            {
                msg.BitPosition = (int)(curPos + advanceBits);
                return string.Empty;
            }
            msg.BitPosition = savedPos;
        }
        return msg.ReadString();
    }

    private static bool TryMakeMatchingLdloc(CodeInstruction stlocIns, out CodeInstruction ldlocIns)
    {
        if (stlocIns.opcode == OpCodes.Stloc_0) { ldlocIns = new CodeInstruction(OpCodes.Ldloc_0); return true; }
        if (stlocIns.opcode == OpCodes.Stloc_1) { ldlocIns = new CodeInstruction(OpCodes.Ldloc_1); return true; }
        if (stlocIns.opcode == OpCodes.Stloc_2) { ldlocIns = new CodeInstruction(OpCodes.Ldloc_2); return true; }
        if (stlocIns.opcode == OpCodes.Stloc_3) { ldlocIns = new CodeInstruction(OpCodes.Ldloc_3); return true; }
        if (stlocIns.opcode == OpCodes.Stloc_S) { ldlocIns = new CodeInstruction(OpCodes.Ldloc_S, stlocIns.operand); return true; }
        if (stlocIns.opcode == OpCodes.Stloc) { ldlocIns = new CodeInstruction(OpCodes.Ldloc, stlocIns.operand); return true; }
        ldlocIns = null!;
        return false;
    }

    private static bool IsSameLocalLoad(CodeInstruction ins, CodeInstruction expectedLdloc)
    {
        if (ins.opcode == expectedLdloc.opcode)
        {
            return expectedLdloc.operand == null || Equals(ins.operand, expectedLdloc.operand);
        }
        if ((ins.opcode == OpCodes.Ldloc || ins.opcode == OpCodes.Ldloc_S)
            && (expectedLdloc.opcode == OpCodes.Ldloc || expectedLdloc.opcode == OpCodes.Ldloc_S))
        {
            return Equals(ins.operand, expectedLdloc.operand);
        }
        return false;
    }

    private static IEnumerable<CodeInstruction> Transpile_MultiPlayerCampaign_ClientRead(
        IEnumerable<CodeInstruction> instructions)
    {
        MethodInfo? skipHelper = typeof(NetworkingOpt).GetMethod(
            nameof(ReadOrSkipCampaignMapSeed),
            BindingFlags.Public | BindingFlags.Static,
            null,
            new[] { typeof(IReadMessage), typeof(byte) },
            null);
        if (skipHelper == null)
        {
            campaignClientReadTranspilerApplied = false;
            return instructions;
        }

        var list = new List<CodeInstruction>(instructions);
        int limit = Math.Min(list.Count - 2, 30);
        for (int i = 11; i < limit; i++)
        {
            if (list[i].opcode != OpCodes.Ldarg_0
                || list[i + 1].opcode != OpCodes.Callvirt || !Equals(list[i + 1].operand, MReadString)
                || !TryMakeMatchingLdloc(list[i + 2], out CodeInstruction mapSeedLd))
            {
                continue;
            }

            if (list[i - 1].opcode != OpCodes.Stfld || list[i - 1].operand is not FieldInfo fSaveId || fSaveId.Name != "saveID"
                || list[i - 5].opcode != OpCodes.Stfld || list[i - 5].operand is not FieldInfo fRoundId || fRoundId.Name != "roundId"
                || list[i - 11].opcode != OpCodes.Ldarg_0
                || list[i - 10].opcode != OpCodes.Callvirt || !Equals(list[i - 10].operand, MReadByte)
                || !TryMakeMatchingLdloc(list[i - 9], out CodeInstruction campIdLd))
            {
                continue;
            }

            int mapSeedReads = 0;
            for (int k = i + 3; k < list.Count; k++)
            {
                if (IsSameLocalLoad(list[k], mapSeedLd))
                {
                    mapSeedReads++;
                }
            }
            if (mapSeedReads != 1)
            {
                continue;
            }

            list[i + 1].opcode = OpCodes.Call;
            list[i + 1].operand = skipHelper;
            list.Insert(i + 1, campIdLd);
            campaignClientReadTranspilerApplied = true;
            return list;
        }

        campaignClientReadTranspilerApplied = false;
        return instructions;
    }
#elif SERVER
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsNonFlaggedClientCharacter(Character ch, IReadOnlyList<Client> clients)
    {
        for (int i = 0; i < clients.Count; i++)
        {
            if (ReferenceEquals(clients[i].Character, ch))
            {
                return true;
            }
        }
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsNearbyPlayerCharacter(bool hasViewPos, Vector2 viewPos, Vector2? secondaryViewPos, Character ch, float nearbyDistSqr)
    {
        if (!hasViewPos) { return false; }
        Vector2 chPos = ch.WorldPosition;
        if (Vector2.DistanceSquared(viewPos, chPos) <= nearbyDistSqr)
        {
            return true;
        }
        if (secondaryViewPos.HasValue && Vector2.DistanceSquared(secondaryViewPos.Value, chPos) <= nearbyDistSqr)
        {
            return true;
        }
        Entity? chViewTarget = ch.ViewTarget;
        if (chViewTarget != null && chViewTarget != ch)
        {
            Vector2 vtPos = chViewTarget.WorldPosition;
            if (Vector2.DistanceSquared(viewPos, vtPos) <= nearbyDistSqr)
            {
                return true;
            }
            if (secondaryViewPos.HasValue && Vector2.DistanceSquared(secondaryViewPos.Value, vtPos) <= nearbyDistSqr)
            {
                return true;
            }
        }
        return false;
    }

    private static float GetLastSentStamp(Dictionary<Entity, float>? map, Entity entity)
    {
        return map != null && map.TryGetValue(entity, out float ts) ? ts : float.NaN;
    }

    private static bool IsSameLastSentStamp(float a, float b)
    {
        return (float.IsNaN(a) && float.IsNaN(b)) || a == b;
    }

    private static bool IsCarriedOverUnsent(
        PosQueueFairnessState fairness,
        Dictionary<Entity, float>? positionUpdateLastSent,
        Entity entity)
    {
        if (!fairness.PrevRestLastSent.TryGetValue(entity, out float prevTs))
        {
            return false;
        }
        return positionUpdateLastSent == null
            || IsSameLastSentStamp(prevTs, GetLastSentStamp(positionUpdateLastSent, entity));
    }

    private static void ResetPosPrioFairness(Queue<Entity> queue)
    {
        if (posPrioFairness != null && posPrioFairness.TryGetValue(queue, out PosQueueFairnessState? state))
        {
            state.PrevRestLastSent.Clear();
            state.StarveStreak = 0;
        }
    }

    internal static void ReorderPendingPositionUpdates(
        Queue<Entity> queue,
        Character? selfChar,
        Vector2 viewPos,
        bool hasViewPos,
        Vector2? secondaryViewPos,
        float nearbyDistSqr,
        IReadOnlyList<Client>? connectedClients,
        Dictionary<Entity, float>? positionUpdateLastSent = null)
    {
        if (queue.Count <= 1)
        {
            ResetPosPrioFairness(queue);
            return;
        }

        bool anyNonFlaggedClientChar = false;
        if (connectedClients != null)
        {
            for (int i = 0; i < connectedClients.Count; i++)
            {
                Character? cc = connectedClients[i].Character;
                if (cc != null && !ReferenceEquals(cc, selfChar) && !cc.IsPlayer)
                {
                    anyNonFlaggedClientChar = true;
                    break;
                }
            }
        }

        Entity? selfEntity = null;
        posPrioSeen.Clear();
        posPrioSubs.Clear();
        posPrioPlayers.Clear();
        posPrioRest.Clear();
        posPrioPromoted.Clear();

        try
        {
            while (queue.Count > 0)
            {
                Entity? entity = queue.Dequeue();
                if (entity == null || !posPrioSeen.Add(entity)) { continue; }

                if (selfChar != null && ReferenceEquals(entity, selfChar))
                {
                    selfEntity = entity;
                }
                else if (entity is Submarine)
                {
                    posPrioSubs.Add(entity);
                }
                else if (entity is Character ch
                    && (ch.IsPlayer || (anyNonFlaggedClientChar && IsNonFlaggedClientCharacter(ch, connectedClients!)))
                    && IsNearbyPlayerCharacter(hasViewPos, viewPos, secondaryViewPos, ch, nearbyDistSqr))
                {
                    posPrioPlayers.Add(entity);
                }
                else
                {
                    posPrioRest.Add(entity);
                }
            }

            PosQueueFairnessState fairness = (posPrioFairness ??= new ConditionalWeakTable<Queue<Entity>, PosQueueFairnessState>()).GetOrCreateValue(queue);
            if (posPrioRest.Count == 0)
            {
                fairness.PrevRestLastSent.Clear();
                fairness.StarveStreak = 0;
            }
            else
            {
                bool anyCarriedOver = false;
                if (fairness.PrevRestLastSent.Count > 0)
                {
                    for (int i = 0; i < posPrioRest.Count; i++)
                    {
                        if (IsCarriedOverUnsent(fairness, positionUpdateLastSent, posPrioRest[i]))
                        {
                            anyCarriedOver = true;
                            break;
                        }
                    }
                }

                if (anyCarriedOver)
                {
                    fairness.StarveStreak++;
                }
                else
                {
                    fairness.StarveStreak = 0;
                }

                if (fairness.StarveStreak >= PosPrioFairnessInterval)
                {
                    for (int i = 0; i < posPrioRest.Count && posPrioPromoted.Count < PosPrioFairnessBatchSize; i++)
                    {
                        Entity restEntity = posPrioRest[i];
                        if (IsCarriedOverUnsent(fairness, positionUpdateLastSent, restEntity))
                        {
                            posPrioPromoted.Add(restEntity);
                        }
                    }
                    fairness.StarveStreak = 0;
                }
            }

            for (int i = 0; i < posPrioPromoted.Count; i++)
            {
                queue.Enqueue(posPrioPromoted[i]);
            }
            if (selfEntity != null)
            {
                queue.Enqueue(selfEntity);
            }
            for (int i = 0; i < posPrioSubs.Count; i++)
            {
                queue.Enqueue(posPrioSubs[i]);
            }
            for (int i = 0; i < posPrioPlayers.Count; i++)
            {
                queue.Enqueue(posPrioPlayers[i]);
            }

            fairness.PrevRestLastSent.Clear();
            for (int i = 0; i < posPrioRest.Count; i++)
            {
                Entity restEntity = posPrioRest[i];
                if (posPrioPromoted.Count > 0 && posPrioPromoted.Contains(restEntity))
                {
                    continue;
                }
                queue.Enqueue(restEntity);
                fairness.PrevRestLastSent[restEntity] = GetLastSentStamp(positionUpdateLastSent, restEntity);
            }
        }
        finally
        {
            posPrioSeen.Clear();
            posPrioSubs.Clear();
            posPrioPlayers.Clear();
            posPrioRest.Clear();
            posPrioPromoted.Clear();
        }
    }

    public static void PrioritizePendingPositionUpdates(Client? c)
    {
        if (c == null) { return; }
        Queue<Entity>? queue = c.PendingPositionUpdates;
        if (queue == null) { return; }
        if (c.NeedsMidRoundSync || queue.Count <= 1)
        {
            ResetPosPrioFairness(queue);
            return;
        }

        Character? selfChar = c.Character;
        Vector2? spectatePos = c.SpectatePos;
        bool hasViewPos = spectatePos.HasValue || selfChar != null;
        Vector2 viewPos = spectatePos ?? (selfChar != null ? selfChar.WorldPosition : Vector2.Zero);
        Vector2? secondaryViewPos = (!spectatePos.HasValue && selfChar?.ViewTarget != null && selfChar.ViewTarget != selfChar)
            ? selfChar.ViewTarget.WorldPosition
            : null;

        float nearbyDist = Math.Max(NetConfig.HighPrioCharacterPositionUpdateDistance * 2.5f, 2500.0f);
        ReorderPendingPositionUpdates(
            queue,
            selfChar,
            viewPos,
            hasViewPos,
            secondaryViewPos,
            nearbyDist * nearbyDist,
            GameMain.Server?.ConnectedClients,
            c.PositionUpdateLastSent);
        FastPosUpdateReorders++;
    }

    private static IEnumerable<CodeInstruction> Transpile_GameServer_ClientWriteIngame(
        IEnumerable<CodeInstruction> instructions)
    {
        MethodInfo? mBehind = typeof(ServerEntityEventManager).GetMethod(
            nameof(ServerEntityEventManager.HowManySecondsClientIsBehind),
            BindingFlags.Public | BindingFlags.Instance,
            null,
            new[] { typeof(Client) },
            null);
        MethodInfo? mPrioritize = typeof(NetworkingOpt).GetMethod(
            nameof(PrioritizePendingPositionUpdates),
            BindingFlags.Public | BindingFlags.Static,
            null,
            new[] { typeof(Client) },
            null);
        if (mBehind == null || mPrioritize == null)
        {
            clientWriteIngameTranspilerApplied = false;
            return instructions;
        }

        var list = new List<CodeInstruction>(instructions);
        for (int i = 1; i < list.Count - 2; i++)
        {
            if (list[i].opcode != OpCodes.Callvirt || !Equals(list[i].operand, mBehind)) { continue; }
            if (list[i - 1].opcode != OpCodes.Ldarg_1) { continue; }
            if (!list[i + 1].IsStloc()) { continue; }
            if (list[i + 2].opcode != OpCodes.Br && list[i + 2].opcode != OpCodes.Br_S) { continue; }

            var ldClient = new CodeInstruction(OpCodes.Ldarg_1);
            if (list[i + 2].labels.Count > 0)
            {
                ldClient.labels.AddRange(list[i + 2].labels);
                list[i + 2].labels.Clear();
            }

            list.InsertRange(i + 2, new[]
            {
                ldClient,
                new CodeInstruction(OpCodes.Call, mPrioritize),
            });
            clientWriteIngameTranspilerApplied = true;
            return list;
        }

        clientWriteIngameTranspilerApplied = false;
        return instructions;
    }
#endif
}
