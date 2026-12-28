using System;

namespace TitanEndpoint.Core.Logs;

public sealed class RingBuffer<T>
{
	private readonly T[] _items;

	private int _start;

	private int _count;

	private readonly object _gate = new object();

	public int Capacity => _items.Length;

	public int Count
	{
		get
		{
			lock (_gate)
			{
				return _count;
			}
		}
	}

	public RingBuffer(int capacity)
	{
		if (capacity <= 0)
		{
			throw new ArgumentOutOfRangeException("capacity");
		}
		_items = new T[capacity];
	}

	public void Add(T item)
	{
		lock (_gate)
		{
			int num = (_start + _count) % _items.Length;
			_items[num] = item;
			if (_count < _items.Length)
			{
				_count++;
			}
			else
			{
				_start = (_start + 1) % _items.Length;
			}
		}
	}

	public T[] Snapshot()
	{
		lock (_gate)
		{
			T[] array = new T[_count];
			for (int i = 0; i < _count; i++)
			{
				array[i] = _items[(_start + i) % _items.Length];
			}
			return array;
		}
	}

	public void Clear()
	{
		lock (_gate)
		{
			Array.Clear(_items, 0, _items.Length);
			_start = 0;
			_count = 0;
		}
	}
}
