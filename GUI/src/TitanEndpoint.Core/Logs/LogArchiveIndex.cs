using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace TitanEndpoint.Core.Logs;

public sealed class LogArchiveIndex
{
	public sealed class ArchiveEntry
	{
		public required string Path { get; init; }

		public DateTimeOffset LastWriteUtc { get; init; }

		public long SizeBytes { get; init; }
	}

	private readonly IReadOnlyList<ArchiveEntry> _entries;

	public IReadOnlyList<ArchiveEntry> Entries => _entries;

	public long TotalRetainedBytes => _entries.Sum((ArchiveEntry e) => e.SizeBytes);

	private LogArchiveIndex(IReadOnlyList<ArchiveEntry> entries)
	{
		_entries = entries;
	}

	public static LogArchiveIndex Build(string logDirectory, CancellationToken ct = default(CancellationToken))
	{
		if (!Directory.Exists(logDirectory))
		{
			return new LogArchiveIndex(Array.Empty<ArchiveEntry>());
		}
		List<ArchiveEntry> list = new List<ArchiveEntry>();
		try
		{
			foreach (string item in Directory.EnumerateFiles(logDirectory, "*.jsonl", SearchOption.TopDirectoryOnly).Concat(Directory.EnumerateFiles(logDirectory, "*.json", SearchOption.TopDirectoryOnly)).Distinct(StringComparer.OrdinalIgnoreCase))
			{
				ct.ThrowIfCancellationRequested();
				try
				{
					FileInfo fileInfo = new FileInfo(item);
					list.Add(new ArchiveEntry
					{
						Path = item,
						LastWriteUtc = new DateTimeOffset(fileInfo.LastWriteTimeUtc, TimeSpan.Zero),
						SizeBytes = fileInfo.Length
					});
				}
				catch (IOException)
				{
				}
				catch (UnauthorizedAccessException)
				{
				}
			}
		}
		catch (UnauthorizedAccessException)
		{
		}
		list.Sort((ArchiveEntry a, ArchiveEntry b) => DateTimeOffset.Compare(b.LastWriteUtc, a.LastWriteUtc));
		return new LogArchiveIndex(list);
	}

	public IReadOnlyList<ArchiveEntry> EntriesInRange(DateTimeOffset? from, DateTimeOffset? to)
	{
		return _entries.Where((ArchiveEntry e) => !from.HasValue || e.LastWriteUtc >= from.Value).ToList();
	}
}
