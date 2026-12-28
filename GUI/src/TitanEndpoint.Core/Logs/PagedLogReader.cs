using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;

namespace TitanEndpoint.Core.Logs;

public static class PagedLogReader
{
	private const int ChunkBytes = 65536;

	public static LogPage ReadPageBackward(string path, long? beforeOffset, int pageSize, CancellationToken ct = default(CancellationToken))
	{
		if (pageSize <= 0)
		{
			throw new ArgumentOutOfRangeException("pageSize");
		}
		using FileStream fileStream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
		long length = fileStream.Length;
		long num = Math.Min(beforeOffset ?? length, length);
		long num2 = num;
		if (num <= 0)
		{
			return new LogPage
			{
				ReachedStartOfFile = true
			};
		}
		List<string> list = new List<string>(pageSize);
		int num3 = 0;
		using MemoryStream memoryStream = new MemoryStream();
		byte[] array = new byte[65536];
		bool flag = false;
		while (list.Count < pageSize && num > 0)
		{
			ct.ThrowIfCancellationRequested();
			int num4 = (int)Math.Min(65536L, num);
			long num5 = num - num4;
			fileStream.Seek(num5, SeekOrigin.Begin);
			int num7;
			for (int num6 = (num7 = ReadFully(fileStream, array, num4)) - 1; num6 >= 0; num6--)
			{
				ct.ThrowIfCancellationRequested();
				if (array[num6] == 10)
				{
					int num8 = num7 - (num6 + 1);
					if (num8 > 0 || memoryStream.Length > 0)
					{
						byte[] array2 = new byte[num8 + memoryStream.Length];
						Array.Copy(array, num6 + 1, array2, 0, num8);
						if (memoryStream.Length > 0)
						{
							Array.Copy(memoryStream.GetBuffer(), 0, array2, num8, (int)memoryStream.Length);
						}
						memoryStream.SetLength(0L);
						string text = Encoding.UTF8.GetString(array2).TrimEnd('\r');
						if (text.Length > 0)
						{
							list.Add(text);
							if (list.Count >= pageSize)
							{
								return new LogPage
								{
									Lines = list,
									NextCursor = num5 + num6,
									ReachedStartOfFile = false,
									SkippedBlankLineCount = num3
								};
							}
						}
						else
						{
							num3++;
						}
					}
					else if (num5 + num6 + 1 < num2)
					{
						num3++;
					}
					num7 = num6;
				}
			}
			if (num7 > 0)
			{
				byte[] array3 = new byte[num7];
				Array.Copy(array, 0, array3, 0, num7);
				byte[] array4 = new byte[array3.Length + memoryStream.Length];
				Array.Copy(array3, array4, array3.Length);
				if (memoryStream.Length > 0)
				{
					Array.Copy(memoryStream.GetBuffer(), 0, array4, array3.Length, (int)memoryStream.Length);
				}
				memoryStream.SetLength(0L);
				memoryStream.Write(array4, 0, array4.Length);
			}
			num = num5;
			if (num == 0L)
			{
				flag = true;
			}
		}
		if (flag && memoryStream.Length > 0)
		{
			string text2 = Encoding.UTF8.GetString(memoryStream.ToArray()).TrimEnd('\r');
			if (text2.Length > 0)
			{
				list.Add(text2);
			}
		}
		return new LogPage
		{
			Lines = list,
			NextCursor = (flag ? ((long?)null) : new long?(num)),
			ReachedStartOfFile = flag,
			SkippedBlankLineCount = num3
		};
	}

	private static int ReadFully(FileStream stream, byte[] buffer, int count)
	{
		int i;
		int num;
		for (i = 0; i < count; i += num)
		{
			num = stream.Read(buffer, i, count - i);
			if (num == 0)
			{
				break;
			}
		}
		return i;
	}
}
