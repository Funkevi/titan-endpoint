using System;
using System.Collections.Generic;

namespace TitanEndpoint.Core.Logs;

public sealed class LogPage
{
	public IReadOnlyList<string> Lines { get; init; } = Array.Empty<string>();

	public long? NextCursor { get; init; }

	public bool ReachedStartOfFile { get; init; }

	public int SkippedBlankLineCount { get; init; }
}
