using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace TitanEndpoint.Core.Logs;

public static class BoundedLogExporter
{
	public enum ExportFormat
	{
		Jsonl,
		JsonArray
	}

	public sealed class ExportOptions
	{
		public int MaxRecords { get; init; } = 10000;

		public long MaxBytes { get; init; } = 52428800L;

		public ExportFormat Format { get; init; }

		public DateTimeOffset? From { get; init; }

		public DateTimeOffset? To { get; init; }

		public string? SearchTerm { get; init; }

		public string? EventType { get; init; }
	}

	public sealed class ExportResult
	{
		public int RecordsWritten { get; init; }

		public long BytesWritten { get; init; }

		public int MalformedLines { get; init; }

		public int PartialWrites { get; init; }

		public bool Truncated { get; init; }

		public string Summary
		{
			get
			{
				if (Truncated)
				{
					return $"Export stopped at limit: {RecordsWritten:N0} records, {BytesWritten:N0} bytes. {MalformedLines} malformed / {PartialWrites} partial lines skipped.";
				}
				return $"Exported {RecordsWritten:N0} records, {BytesWritten:N0} bytes. {MalformedLines} malformed / {PartialWrites} partial lines skipped.";
			}
		}
	}

	public static async Task<ExportResult> ExportAsync(IEnumerable<string> logDirectories, Stream destination, ExportOptions options, CancellationToken ct = default(CancellationToken))
	{
		LogQuery query = new LogQuery
		{
			From = options.From,
			To = options.To,
			SearchTerm = options.SearchTerm,
			EventType = options.EventType,
			MaxResults = ((options.MaxRecords > 0) ? options.MaxRecords : 10000)
		};
		LogQuery.QueryResult queryResult = await Task.Run(() => query.Execute(logDirectories, ct), ct);
		int written = 0;
		long bytes = 0L;
		bool truncated = queryResult.Truncated;
		StreamWriter writer = new StreamWriter(destination, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), -1, leaveOpen: true);
		await using (writer)
		{
			if (options.Format == ExportFormat.JsonArray)
			{
				await writer.WriteLineAsync("[");
			}
			for (int i = 0; i < queryResult.Records.Count; i++)
			{
				ct.ThrowIfCancellationRequested();
				LogQuery.LogQueryRecord logQueryRecord = queryResult.Records[i];
				string text2;
				if (options.Format == ExportFormat.JsonArray)
				{
					string text = ((i < queryResult.Records.Count - 1) ? "," : "");
					text2 = "  " + logQueryRecord.RawJson + text;
				}
				else
				{
					text2 = logQueryRecord.RawJson;
				}
				int lineBytes = Encoding.UTF8.GetByteCount(text2) + 1;
				if (options.MaxBytes > 0 && bytes + lineBytes > options.MaxBytes)
				{
					truncated = true;
					break;
				}
				await writer.WriteLineAsync(text2);
				bytes += lineBytes;
				written++;
			}
			if (options.Format == ExportFormat.JsonArray)
			{
				await writer.WriteLineAsync("]");
			}
			await writer.FlushAsync();
		}
		return new ExportResult
		{
			RecordsWritten = written,
			BytesWritten = bytes,
			MalformedLines = queryResult.MalformedLineCount,
			PartialWrites = queryResult.PartialWriteCount,
			Truncated = truncated
		};
	}

	public static async Task<ExportResult> ExportToFileAsync(IEnumerable<string> logDirectories, string filePath, ExportOptions options, CancellationToken ct = default(CancellationToken))
	{
		ExportResult result;
		await using (FileStream file = new FileStream(filePath, FileMode.Create, FileAccess.Write, FileShare.None, 65536, FileOptions.Asynchronous))
		{
			result = await ExportAsync(logDirectories, file, options, ct);
		}
		return result;
	}
}
