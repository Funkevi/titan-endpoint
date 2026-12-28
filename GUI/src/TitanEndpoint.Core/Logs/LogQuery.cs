using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;

namespace TitanEndpoint.Core.Logs;

public sealed class LogQuery
{
	public sealed class QueryResult
	{
		public IReadOnlyList<LogQueryRecord> Records { get; init; } = Array.Empty<LogQueryRecord>();

		public int MalformedLineCount { get; init; }

		public int ParseFailureCount { get; init; }

		public int PartialWriteCount { get; init; }

		public bool Truncated { get; init; }

		public int ArchivesScanned { get; init; }
	}

	public sealed class LogQueryRecord
	{
		public required string RawJson { get; init; }

		public required string SourceFile { get; init; }

		public DateTimeOffset EventTime { get; init; }

		public string? EventType { get; init; }
	}

	public DateTimeOffset? From { get; init; }

	public DateTimeOffset? To { get; init; }

	public string? SearchTerm { get; init; }

	public string? EventType { get; init; }

	public int MaxResults { get; init; } = 500;

	public QueryResult Execute(IEnumerable<string> logDirectories, CancellationToken ct = default(CancellationToken))
	{
		List<LogQueryRecord> list = new List<LogQueryRecord>();
		int num = 0;
		int num2 = 0;
		int num3 = 0;
		int num4 = 0;
		bool flag = false;
		List<(string, DateTimeOffset)> list2 = new List<(string, DateTimeOffset)>();
		foreach (string logDirectory in logDirectories)
		{
			ct.ThrowIfCancellationRequested();
			LogArchiveIndex logArchiveIndex = LogArchiveIndex.Build(logDirectory, ct);
			foreach (LogArchiveIndex.ArchiveEntry item2 in (From.HasValue || To.HasValue) ? logArchiveIndex.EntriesInRange(From, To) : logArchiveIndex.Entries)
			{
				list2.Add((item2.Path, item2.LastWriteUtc));
			}
		}
		list2.Sort(((string Path, DateTimeOffset LastWriteUtc) a, (string Path, DateTimeOffset LastWriteUtc) b) => DateTimeOffset.Compare(b.LastWriteUtc, a.LastWriteUtc));
		foreach (var item3 in list2)
		{
			string item = item3.Item1;
			ct.ThrowIfCancellationRequested();
			num4++;
			long? beforeOffset = null;
			do
			{
				ct.ThrowIfCancellationRequested();
				LogPage logPage;
				try
				{
					logPage = PagedLogReader.ReadPageBackward(item, beforeOffset, 100, ct);
				}
				catch (IOException)
				{
					num2++;
					break;
				}
				catch (UnauthorizedAccessException)
				{
					num2++;
					break;
				}
				num3 += logPage.SkippedBlankLineCount;
				foreach (string line in logPage.Lines)
				{
					ct.ThrowIfCancellationRequested();
					if (string.IsNullOrWhiteSpace(line))
					{
						num3++;
					}
					else
					{
						if (!string.IsNullOrEmpty(SearchTerm) && !line.Contains(SearchTerm, StringComparison.OrdinalIgnoreCase))
						{
							continue;
						}
						DateTimeOffset result = DateTimeOffset.MinValue;
						string text = null;
						try
						{
							using JsonDocument jsonDocument = JsonDocument.Parse(line);
							JsonElement rootElement = jsonDocument.RootElement;
							JsonElement value3;
							JsonElement value4;
							JsonElement value5;
							if (rootElement.TryGetProperty("t_unix_ms", out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var value2))
							{
								result = DateTimeOffset.FromUnixTimeMilliseconds(value2);
							}
							else if (rootElement.TryGetProperty("ts", out value3) && value3.ValueKind == JsonValueKind.String)
							{
								DateTimeOffset.TryParse(value3.GetString(), out result);
							}
							else if (rootElement.TryGetProperty("timestamp", out value4) && value4.ValueKind == JsonValueKind.String)
							{
								DateTimeOffset.TryParse(value4.GetString(), out result);
							}
							else if (rootElement.TryGetProperty("event_time", out value5) && value5.ValueKind == JsonValueKind.String)
							{
								DateTimeOffset.TryParse(value5.GetString(), out result);
							}
							JsonElement value7;
							JsonElement value8;
							if (rootElement.TryGetProperty("event_type", out var value6))
							{
								text = value6.GetString();
							}
							else if (rootElement.TryGetProperty("type", out value7))
							{
								text = value7.GetString();
							}
							else if (rootElement.TryGetProperty("action", out value8))
							{
								text = value8.GetString();
							}
						}
						catch (Exception ex3) when ((ex3 is JsonException || ex3 is ArgumentOutOfRangeException) ? true : false)
						{
							num++;
							continue;
						}
						if ((!From.HasValue || !(result != DateTimeOffset.MinValue) || !(result < From.Value)) && (!To.HasValue || !(result != DateTimeOffset.MinValue) || !(result >= To.Value)) && (string.IsNullOrWhiteSpace(EventType) || string.Equals(text, EventType.Trim(), StringComparison.OrdinalIgnoreCase)))
						{
							list.Add(new LogQueryRecord
							{
								RawJson = line,
								SourceFile = item,
								EventTime = result,
								EventType = text
							});
							if (MaxResults > 0 && list.Count >= MaxResults)
							{
								flag = true;
								break;
							}
						}
					}
				}
				if (flag || logPage.ReachedStartOfFile || !logPage.NextCursor.HasValue)
				{
					break;
				}
				beforeOffset = logPage.NextCursor;
			}
			while (!flag);
			if (flag)
			{
				break;
			}
		}
		list.Sort((LogQueryRecord a, LogQueryRecord b) =>
		{
			if (a.EventTime == DateTimeOffset.MinValue && b.EventTime == DateTimeOffset.MinValue)
			{
				return 0;
			}
			if (a.EventTime == DateTimeOffset.MinValue)
			{
				return 1;
			}
			return (b.EventTime == DateTimeOffset.MinValue) ? (-1) : DateTimeOffset.Compare(b.EventTime, a.EventTime);
		});
		return new QueryResult
		{
			Records = list,
			MalformedLineCount = num,
			ParseFailureCount = num2,
			PartialWriteCount = num3,
			Truncated = flag,
			ArchivesScanned = num4
		};
	}
}
