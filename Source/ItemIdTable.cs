using System;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Barotrauma;

namespace BaroTurbo;

internal abstract class ItemOwned
{
    internal readonly Item OwnerItem;

    protected ItemOwned(Item ownerItem)
    {
        OwnerItem = ownerItem;
    }
}

internal sealed class ItemIdTable<T> where T : ItemOwned
{
    private T?[] entries = Array.Empty<T?>();

    public bool IsInitialized => entries.Length > 0;

    public void Init(int initialCapacity = 8192)
    {
        entries = new T?[initialCapacity];
    }

    public void Clear()
    {
        T?[] arr = entries;
        if (arr.Length > 0)
        {
            Array.Clear(arr, 0, arr.Length);
        }
    }

    public void Reset()
    {
        Clear();
        entries = Array.Empty<T?>();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryGet(Item item, [NotNullWhen(true)] out T? value)
    {
        int id = item.ID;
        T?[] arr = entries;
        if ((uint)id < (uint)arr.Length)
        {
            T? entry = arr[id];
            if (entry != null && ReferenceEquals(entry.OwnerItem, item))
            {
                value = entry;
                return true;
            }
        }
        value = null;
        return false;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public T Set(Item item, T value)
    {
        int id = item.ID;
        if (id >= 0)
        {
            T?[] arr = entries;
            if (id >= arr.Length)
            {
                int newSize = Math.Max(arr.Length == 0 ? 8192 : arr.Length * 2, id + 256);
                Array.Resize(ref arr, newSize);
                entries = arr;
            }
            arr[id] = value;
        }
        return value;
    }
}
