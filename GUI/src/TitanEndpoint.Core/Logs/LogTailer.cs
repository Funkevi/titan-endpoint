using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using TitanEndpoint.Core.Config;
using TitanEndpoint.Core.Json;
using TitanEndpoint.Core.ProcessControl;

namespace TitanEndpoint.Core.Logs;

public sealed class LogTailer : IDisposable
{
	private const int SeedBytes = 1048576;

	private const int ChunkBytes = 65536;

	private const int PollMs = 750;

	private const int RateWindowSeconds = 10;

	private readonly Dictionary<string, long> _offsets = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);

	private readonly Dictionary<string, DateTime> _fileCreationTimes = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);

	private readonly Queue<DateTime> _recentAddTimes = new Queue<DateTime>();

	private bool _everAttached;

	private long _sequenceCounter;

	private CancellationTokenSource? _cts;

	private Task? _loopTask;

	private string? _lastRecentEventLine;

	public EndpointDefinition Definition { get; }

	public RingBuffer<JsonRecord> Records { get; }

	public string? ActiveFilePath { get; private set; }

	public long ActiveFileSizeBytes { get; private set; }

	public DateTimeOffset? ActiveFileLastWriteUtc { get; private set; }

	public DateTimeOffset? LastPollUtc { get; private set; }

	public long TotalLinesRead { get; private set; }

	public long SeedRecordCount { get; private set; }

	public long ParseErrorCount { get; private set; }

	public long ReadFailureCount { get; private set; }

	public string? LastErrorMessage { get; private set; }

	public long RotationDetectedCount { get; private set; }

	public bool DirectoryExists { get; private set; }

	public JsonRecord? LastHealth { get; private set; }

	public double EventsPerSecond { get; private set; }

	public bool SaveLogsIsOff { get; set; }

	public EndpointControlClient? ControlClient { get; set; }

	public event EventHandler? Changed;

	public LogTailer(EndpointDefinition definition, int capacity = 5000)
	{
		Definition = definition;
		Records = new RingBuffer<JsonRecord>(capacity);
	}

	public void Start()
	{
		if (_loopTask == null)
		{
			_cts = new CancellationTokenSource();
			_loopTask = Task.Run(() => LoopAsync(_cts.Token));
		}
	}

	public void Stop()
	{
		_cts?.Cancel();
		try
		{
			_loopTask?.Wait(2000);
		}
		catch
		{
		}
		_cts?.Dispose();
		_cts = null;
		_loopTask = null;
	}

	private async Task LoopAsync(CancellationToken token)
	{
		using PeriodicTimer timer = new PeriodicTimer(TimeSpan.FromMilliseconds(750.0));
		bool flag;
		do
		{
			try
			{
				PollOnce();
			}
			catch (Exception ex)
			{
				ReadFailureCount++;
				LastErrorMessage = ex.Message;
			}
			try
			{
				await PollRecentEventsAsync();
			}
			catch
			{
			}
			flag = !token.IsCancellationRequested;
			if (flag)
			{
				flag = await SafeWaitAsync(timer, token);
			}
		}
		while (flag);
	}

	private static async Task<bool> SafeWaitAsync(PeriodicTimer timer, CancellationToken token)
	{
		try
		{
			return await timer.WaitForNextTickAsync(token);
		}
		catch (OperationCanceledException)
		{
			return false;
		}
	}

	private void PollOnce()
	{
		DirectoryExists = Directory.Exists(Definition.LogDirectory);
		if (!DirectoryExists)
		{
			ActiveFilePath = null;
			RaiseChanged();
			return;
		}
		FileInfo fileInfo = FindActiveFile();
		if (fileInfo == null)
		{
			ActiveFilePath = null;
			RaiseChanged();
			return;
		}
		bool flag = fileInfo.FullName != ActiveFilePath;
		bool num = _fileCreationTimes.TryGetValue(fileInfo.FullName, out var value) && value != fileInfo.CreationTimeUtc;
		_fileCreationTimes[fileInfo.FullName] = fileInfo.CreationTimeUtc;
		long valueOrDefault = _offsets.GetValueOrDefault(fileInfo.FullName, -1L);
		bool flag2 = valueOrDefault >= 0 && fileInfo.Length < valueOrDefault;
		bool flag3 = num | flag2;
		bool flag4 = flag | flag3;
		if (flag3)
		{
			_offsets.Remove(fileInfo.FullName);
			RotationDetectedCount++;
		}
		else if (flag)
		{
			RotationDetectedCount++;
		}
		ActiveFilePath = fileInfo.FullName;
		ActiveFileSizeBytes = fileInfo.Length;
		ActiveFileLastWriteUtc = fileInfo.LastWriteTimeUtc;
		LastPollUtc = DateTimeOffset.UtcNow;
		try
		{
			if (flag4 && !_offsets.ContainsKey(fileInfo.FullName))
			{
				bool flag5 = !_everAttached;
				long num2 = (flag5 ? Math.Max(0L, fileInfo.Length - 1048576) : 0);
				ReadAppendedLines(fileInfo.FullName, num2, num2 > 0, flag5);
				_everAttached = true;
			}
			else
			{
				long valueOrDefault2 = _offsets.GetValueOrDefault(fileInfo.FullName, 0L);
				if (fileInfo.Length > valueOrDefault2)
				{
					ReadAppendedLines(fileInfo.FullName, valueOrDefault2, alignToNextNewline: false, isSeedHistory: false);
				}
			}
		}
		catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException) ? true : false)
		{
			ReadFailureCount++;
			LastErrorMessage = ex.Message;
		}
		TrimRateWindow();
		RaiseChanged();
	}

	private FileInfo? FindActiveFile()
	{
		FileInfo fileInfo = null;
		string[] array = Definition.LogFilePattern.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
		foreach (string searchPattern in array)
		{
			IEnumerable<string> enumerable;
			try
			{
				enumerable = Directory.EnumerateFiles(Definition.LogDirectory, searchPattern);
			}
			catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException) ? true : false)
			{
				ReadFailureCount++;
				LastErrorMessage = ex.Message;
				continue;
			}
			foreach (string item in enumerable)
			{
				FileInfo fileInfo2 = new FileInfo(item);
				if (fileInfo == null || fileInfo2.LastWriteTimeUtc > fileInfo.LastWriteTimeUtc)
				{
					fileInfo = fileInfo2;
				}
			}
		}
		return fileInfo;
	}

	private void ReadAppendedLines(string path, long fromOffset, bool alignToNextNewline, bool isSeedHistory)
	{
		using FileStream fileStream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
		if (fromOffset > fileStream.Length)
		{
			fromOffset = 0L;
		}
		fileStream.Seek(fromOffset, SeekOrigin.Begin);
		if (fileStream.Length - fromOffset <= 0)
		{
			_offsets[path] = fromOffset;
			return;
		}
		byte[] array = new byte[65536];
		using MemoryStream memoryStream = new MemoryStream();
		bool flag = !alignToNextNewline;
		long value = fromOffset;
		long num = fromOffset;
		int num2;
		while ((num2 = fileStream.Read(array, 0, array.Length)) > 0)
		{
			int num3 = 0;
			for (int i = 0; i < num2; i++)
			{
				if (array[i] == 10)
				{
					int num4 = i - num3;
					byte[] array2;
					if (memoryStream.Length == 0L)
					{
						array2 = new byte[num4];
						Array.Copy(array, num3, array2, 0, num4);
					}
					else
					{
						memoryStream.Write(array, num3, num4);
						array2 = memoryStream.ToArray();
						memoryStream.SetLength(0L);
					}
					if (!flag)
					{
						flag = true;
					}
					else
					{
						ProcessLine(array2, isSeedHistory);
					}
					num3 = i + 1;
					value = num + num3;
				}
			}
			if (num3 < num2)
			{
				memoryStream.Write(array, num3, num2 - num3);
			}
			num += num2;
		}
		_offsets[path] = value;
	}

	private void ProcessLine(byte[] lineBytes, bool isSeedHistory)
	{
		if (lineBytes.Length != 0)
		{
			string line = Encoding.UTF8.GetString(lineBytes).TrimEnd('\r');
			ProcessLine(line, isSeedHistory);
		}
	}

	private void ProcessLine(string line, bool isSeedHistory)
	{
		if (line.Length == 0)
		{
			return;
		}
		JsonRecord jsonRecord = JsonRecord.TryParse(line, DateTimeOffset.UtcNow, ++_sequenceCounter, isSeedHistory);
		if (jsonRecord == null)
		{
			ParseErrorCount++;
			return;
		}
		Records.Add(jsonRecord);
		if (isSeedHistory)
		{
			SeedRecordCount++;
		}
		else
		{
			TotalLinesRead++;
			_recentAddTimes.Enqueue(DateTime.UtcNow);
		}
		if (jsonRecord.IsCollectorHealth)
		{
			LastHealth = jsonRecord;
		}
	}

	private async Task PollRecentEventsAsync()
	{
		if (!SaveLogsIsOff || ControlClient == null)
		{
			return;
		}
		ControlResponse controlResponse = await ControlClient.SendAsync("GetRecentEvents", null, TimeSpan.FromSeconds(2.0));
		if (!controlResponse.Ok || !controlResponse.Root.TryGetProperty("recent_events", out var value) || value.ValueKind != JsonValueKind.Array)
		{
			return;
		}
		List<string> list = new List<string>();
		foreach (JsonElement item in value.EnumerateArray())
		{
			if (item.ValueKind == JsonValueKind.Object)
			{
				list.Add(item.GetRawText());
			}
		}
		if (list.Count == 0)
		{
			return;
		}
		int num = 0;
		if (_lastRecentEventLine != null)
		{
			int num2 = list.LastIndexOf(_lastRecentEventLine);
			if (num2 >= 0)
			{
				num = num2 + 1;
			}
		}
		for (int i = num; i < list.Count; i++)
		{
			ProcessLine(list[i], isSeedHistory: false);
		}
		_lastRecentEventLine = list[list.Count - 1];
		TrimRateWindow();
		RaiseChanged();
	}

	private void TrimRateWindow()
	{
		DateTime dateTime = DateTime.UtcNow.AddSeconds(-10.0);
		while (_recentAddTimes.Count > 0 && _recentAddTimes.Peek() < dateTime)
		{
			_recentAddTimes.Dequeue();
		}
		EventsPerSecond = (double)_recentAddTimes.Count / 10.0;
	}

	private void RaiseChanged()
	{
		Changed?.Invoke(this, EventArgs.Empty);
	}

	public void Dispose()
	{
		Stop();
	}
}
