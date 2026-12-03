#if !IS_UNO_RUNTIMETEST_PROJECT
#pragma warning disable
#endif

#if !UNO_RUNTIMETESTS_DISABLE_EMBEDDEDRUNNER && !UNO_RUNTIMETESTS_DISABLE_UI
#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;

namespace Uno.UI.RuntimeTests.Engine;

/// <summary>
/// Streams the test results to an external runner while the tests are running, so that the runner can still report
/// the completed tests when the run does not complete (e.g. the runner times out, or the browser crashes).
/// </summary>
/// <remarks>
/// At most one request is in flight: the results reported meanwhile are sent together by the next one.
/// Each request is a JSON object: <c>{ "assembly": "...", "running": "..." | null, "index": 0, "results": [ { "name", "result", "duration", "message" } ] }</c>,
/// where <c>running</c> is the test case that is currently running, <c>results</c> are the results reported since the previous request,
/// and <c>index</c> is the number of results sent before them, which lets the runner ignore the results it already received
/// (when a request it received is sent again because the app did not get the response).
/// The test engine may report from any thread: the state is only accessed under the lock, and a single loop sends the requests.
/// </remarks>
internal sealed class TestRunProgressReporter
{
	// A failed request is sent again after 1s, 2s, 4s and 8s: progress reporting only stops if the runner is unreachable for about 15s
	private const int MaxConsecutiveFailures = 5;

	private readonly object _gate = new();
	private readonly string _url;
	private readonly string? _assemblyName;
	private readonly Func<string, byte[], Task<bool>> _post;
	private readonly Func<TimeSpan, Task> _delay;
	private readonly List<TestCaseResult> _pending = new();
	private string? _runningTest;
	private int _sentCount;
	private bool _hasChanges;
	private bool _isSending;
	private bool _isDisabled;
	private int _consecutiveFailures;

	public TestRunProgressReporter(string url, string? assemblyName)
		: this(url, assemblyName, (u, content) => WasmTestResultReporter.TryPostProgressAsync(u, content))
	{
	}

	internal TestRunProgressReporter(string url, string? assemblyName, Func<string, byte[], Task<bool>> post, Func<TimeSpan, Task>? delay = null)
	{
		_url = url;
		_assemblyName = assemblyName;
		_post = post;
		_delay = delay ?? (duration => Task.Delay(duration));
	}

	/// <summary>
	/// Completes when no request is in flight and nothing remains to be sent.
	/// </summary>
	/// <remarks>For tests only: read without the lock, so the results must be reported from a single thread.</remarks>
	internal Task Idle { get; private set; } = Task.CompletedTask;

	/// <summary>
	/// Gets the number of results waiting to be sent.
	/// </summary>
	internal int PendingCount
	{
		get
		{
			lock (_gate)
			{
				return _pending.Count;
			}
		}
	}

	public void OnTestCaseStarted(string testName)
	{
		lock (_gate)
		{
			if (_isDisabled)
			{
				return;
			}

			_runningTest = testName;
			_hasChanges = true;
		}

		EnsureSending();
	}

	public void OnTestCaseCompleted(TestCaseResult result)
	{
		lock (_gate)
		{
			if (_isDisabled)
			{
				return; // Nothing would ever send it
			}

			_pending.Add(result);
			// The engine runs the test cases one at a time, so the running one completed.
			// Not compared by name: a result reported while no test case is running (e.g. a cleanup failure) has another name anyway.
			_runningTest = null;
			_hasChanges = true;
		}

		EnsureSending();
	}

	private void EnsureSending()
	{
		lock (_gate)
		{
			if (_isSending || _isDisabled)
			{
				return;
			}

			_isSending = true;
			Idle = SendAsync();
		}
	}

	private async Task SendAsync()
	{
		// Let the caller (i.e. the test engine) continue: the results it reports meanwhile are sent with this request.
		await Task.Yield();

		while (true)
		{
			TestCaseResult[] batch;
			string? runningTest;
			int index;
			lock (_gate)
			{
				if (!_hasChanges || _isDisabled)
				{
					_isSending = false;
					return;
				}

				batch = _pending.ToArray();
				_pending.Clear();
				runningTest = _runningTest;
				index = _sentCount;
				_hasChanges = false;
			}

			bool success;
			try
			{
				success = await _post(_url, Serialize(_assemblyName, runningTest, index, batch)).ConfigureAwait(false);
			}
			catch (Exception error)
			{
				LogError($"Failed to report the test progress: {error.Message}");
				success = false;
			}

			TimeSpan retryDelay;
			lock (_gate)
			{
				if (success)
				{
					_sentCount += batch.Length;
					_consecutiveFailures = 0;
					continue;
				}

				if (++_consecutiveFailures >= MaxConsecutiveFailures)
				{
					LogError($"Failed to report the test progress {MaxConsecutiveFailures} times in a row, no longer reporting it to {_url}.");
					_isDisabled = true;
					_pending.Clear();
					_isSending = false;
					return;
				}

				// Send these results again with the next request, which has the same index
				_pending.InsertRange(0, batch);
				_hasChanges = true;
				retryDelay = TimeSpan.FromSeconds(Math.Pow(2, _consecutiveFailures - 1));
			}

			await _delay(retryDelay).ConfigureAwait(false);
		}
	}

	internal static byte[] Serialize(string? assemblyName, string? runningTest, int index, IReadOnlyList<TestCaseResult> results)
	{
		using var stream = new MemoryStream();
		using (var writer = new Utf8JsonWriter(stream))
		{
			writer.WriteStartObject();
			writer.WriteString("assembly", assemblyName);
			writer.WriteString("running", runningTest);
			writer.WriteNumber("index", index);
			writer.WriteStartArray("results");
			foreach (var result in results)
			{
				writer.WriteStartObject();
				writer.WriteString("name", result.TestName);
				writer.WriteString("result", result.TestResult.ToString());
				writer.WriteNumber("duration", result.Duration.TotalSeconds);
				writer.WriteString("message", result.Message);
				writer.WriteEndObject();
			}
			writer.WriteEndArray();
			writer.WriteEndObject();
		}

		return stream.ToArray();
	}

	private static void LogError(string message)
		=> Console.Error.WriteLine($"[TestRunProgressReporter] {message}");
}
#endif
