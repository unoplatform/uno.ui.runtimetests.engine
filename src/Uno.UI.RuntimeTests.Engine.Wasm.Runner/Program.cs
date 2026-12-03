using System.CommandLine;
using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Spectre.Console;

namespace Uno.UI.RuntimeTests.Engine.Wasm.Runner;

/// <summary>
/// Colored console logging helper using Spectre.Console.
/// </summary>
internal static class Log
{
	public static void Info(string message) =>
		AnsiConsole.MarkupLine($"[blue][[WasmRunner]][/] {Markup.Escape(message)}");

	public static void Success(string message) =>
		AnsiConsole.MarkupLine($"[green][[WasmRunner]][/] {Markup.Escape(message)}");

	public static void Warning(string message) =>
		AnsiConsole.MarkupLine($"[yellow][[WasmRunner]][/] {Markup.Escape(message)}");

	public static void Error(string message) =>
		AnsiConsole.MarkupLine($"[red][[WasmRunner]] Error:[/] {Markup.Escape(message)}");

	public static void Server(string message) =>
		AnsiConsole.MarkupLine($"[magenta][[Server]][/] {Markup.Escape(message)}");

	public static void ServerError(string message) =>
		AnsiConsole.MarkupLine($"[red][[Server]] Error:[/] {Markup.Escape(message)}");

	public static void Browser(string stream, string message) =>
		AnsiConsole.MarkupLine($"[grey][[Browser:{stream}]][/] [dim]{Markup.Escape(message)}[/]");

	public static void Status(string message) =>
		AnsiConsole.MarkupLine($"[cyan][[Status]][/] {Markup.Escape(message)}");

	public static void Detail(string label, string value) =>
		AnsiConsole.MarkupLine($"[blue][[WasmRunner]][/] [grey]{Markup.Escape(label)}:[/] {Markup.Escape(value)}");
}

class Program
{
	/// <summary>
	/// Delay granted to an in-flight results POST when the browser exits before results are received.
	/// </summary>
	static readonly TimeSpan BrowserExitGracePeriod = TimeSpan.FromSeconds(5);

	static Task<int> Main(string[] args)
		=> CreateRootCommand().InvokeAsync(args);

	internal static RootCommand CreateRootCommand()
	{
		var rootCommand = new RootCommand("Uno Platform WASM Runtime Tests Runner\n\nPrerequisites:\n  - Install Playwright: npx playwright install chromium\n  - Or: dotnet tool install -g Microsoft.Playwright.CLI && playwright install chromium");

		// Run subcommand (also the default)
		var runCommand = new Command("run", "Run WASM runtime tests");

		var appPathOption = new Option<DirectoryInfo>(
			name: "--app-path",
			description: "Path to the published WASM app directory")
		{
			IsRequired = true
		};

		var outputOption = new Option<FileInfo>(
			name: "--output",
			description: "Path where test results will be written")
		{
			IsRequired = true
		};

		var filterOption = new Option<string?>(
			name: "--filter",
			description: "Test filter expression",
			getDefaultValue: () => null);

		var timeoutOption = new Option<int>(
			name: "--timeout",
			description: "Timeout in seconds for test execution (0 = no timeout)",
			getDefaultValue: () => 300);
		timeoutOption.AddValidator(result =>
		{
			// Non-integer values (e.g. "--timeout abc") are already reported by the parser; reading the value here would throw.
			if (result.Tokens is [var token] && int.TryParse(token.Value, out var timeoutSeconds))
			{
				result.ErrorMessage = RunnerTimeout.Validate(timeoutSeconds);
			}
		});

		var portOption = new Option<int>(
			name: "--port",
			description: "Port to serve the WASM app on",
			getDefaultValue: () => 0); // 0 = auto-assign

		var headlessOption = new Option<bool>(
			name: "--headless",
			description: "Run browser in headless mode",
			getDefaultValue: () => true);

		var browserPathOption = new Option<FileInfo?>(
			name: "--browser-path",
			description: "Path to the browser executable (auto-detected if not specified)",
			getDefaultValue: () => null);

		var browserArgOption = new Option<string[]>(
			name: "--browser-arg",
			description: "Additional argument to pass to the browser (can be specified multiple times)")
		{
			AllowMultipleArgumentsPerToken = true
		};

		var queryParamOption = new Option<string[]>(
			name: "--query-param",
			description: "Additional query parameter to pass to the app URL in key=value format (can be specified multiple times)")
		{
			AllowMultipleArgumentsPerToken = true
		};

		var browserLogLevelOption = new Option<string>(
			name: "--browser-log-level",
			description: "Browser logging level: 'none' (suppress all), 'minimal' (errors only), 'verbose' (full logging)",
			getDefaultValue: () => "minimal");

		var aotProfileOutputOption = new Option<FileInfo?>(
			name: "--aot-profile-output",
			description: "Path where AOT profile data will be written (requires app built with WasmShellGenerateAOTProfile=true)",
			getDefaultValue: () => null);

		var shardIndexOption = new Option<int?>(
			name: "--shard-index",
			description: "1-based shard index (1 to total-shards). Fallback: UNO_RUNTIME_TESTS_SHARD_INDEX env var, then Azure Pipelines SYSTEM_JOBPOSITIONINPHASE.",
			getDefaultValue: () => null);

		var totalShardsOption = new Option<int?>(
			name: "--total-shards",
			description: "Total number of shards. Fallback: UNO_RUNTIME_TESTS_TOTAL_SHARDS env var, then Azure Pipelines SYSTEM_TOTALJOBSINPHASE.",
			getDefaultValue: () => null);

		runCommand.AddOption(appPathOption);
		runCommand.AddOption(outputOption);
		runCommand.AddOption(filterOption);
		runCommand.AddOption(timeoutOption);
		runCommand.AddOption(portOption);
		runCommand.AddOption(headlessOption);
		runCommand.AddOption(browserPathOption);
		runCommand.AddOption(browserArgOption);
		runCommand.AddOption(queryParamOption);
		runCommand.AddOption(browserLogLevelOption);
		runCommand.AddOption(aotProfileOutputOption);
		runCommand.AddOption(shardIndexOption);
		runCommand.AddOption(totalShardsOption);

		runCommand.SetHandler(async (context) =>
		{
			var appPath = context.ParseResult.GetValueForOption(appPathOption)!;
			var output = context.ParseResult.GetValueForOption(outputOption)!;
			var filter = context.ParseResult.GetValueForOption(filterOption);
			var timeout = context.ParseResult.GetValueForOption(timeoutOption);
			var port = context.ParseResult.GetValueForOption(portOption);
			var headless = context.ParseResult.GetValueForOption(headlessOption);
			var browserPath = context.ParseResult.GetValueForOption(browserPathOption);
			var browserArgs = context.ParseResult.GetValueForOption(browserArgOption) ?? [];
			var queryParams = context.ParseResult.GetValueForOption(queryParamOption) ?? [];
			var browserLogLevel = context.ParseResult.GetValueForOption(browserLogLevelOption)!;
			var aotProfileOutput = context.ParseResult.GetValueForOption(aotProfileOutputOption);
			var shardIndex = context.ParseResult.GetValueForOption(shardIndexOption);
			var totalShards = context.ParseResult.GetValueForOption(totalShardsOption);

			var exitCode = await RunTests(appPath, output, filter, timeout, port, headless, browserPath, browserArgs, queryParams, browserLogLevel, aotProfileOutput, shardIndex, totalShards, context.GetCancellationToken());
			context.ExitCode = exitCode;
		});

		rootCommand.AddCommand(runCommand);

		// Also add the run options to root command for convenience (backward compat)
		rootCommand.AddOption(appPathOption);
		rootCommand.AddOption(outputOption);
		rootCommand.AddOption(filterOption);
		rootCommand.AddOption(timeoutOption);
		rootCommand.AddOption(portOption);
		rootCommand.AddOption(headlessOption);
		rootCommand.AddOption(browserPathOption);
		rootCommand.AddOption(browserArgOption);
		rootCommand.AddOption(queryParamOption);
		rootCommand.AddOption(browserLogLevelOption);
		rootCommand.AddOption(aotProfileOutputOption);
		rootCommand.AddOption(shardIndexOption);
		rootCommand.AddOption(totalShardsOption);

		rootCommand.SetHandler(async (context) =>
		{
			var appPath = context.ParseResult.GetValueForOption(appPathOption);
			var output = context.ParseResult.GetValueForOption(outputOption);

			// If no options provided, show help
			if (appPath is null || output is null)
			{
				return;
			}

			var filter = context.ParseResult.GetValueForOption(filterOption);
			var timeout = context.ParseResult.GetValueForOption(timeoutOption);
			var port = context.ParseResult.GetValueForOption(portOption);
			var headless = context.ParseResult.GetValueForOption(headlessOption);
			var browserPath = context.ParseResult.GetValueForOption(browserPathOption);
			var browserArgs = context.ParseResult.GetValueForOption(browserArgOption) ?? [];
			var queryParams = context.ParseResult.GetValueForOption(queryParamOption) ?? [];
			var browserLogLevel = context.ParseResult.GetValueForOption(browserLogLevelOption)!;
			var aotProfileOutput = context.ParseResult.GetValueForOption(aotProfileOutputOption);
			var shardIndex = context.ParseResult.GetValueForOption(shardIndexOption);
			var totalShards = context.ParseResult.GetValueForOption(totalShardsOption);

			var exitCode = await RunTests(appPath, output, filter, timeout, port, headless, browserPath, browserArgs, queryParams, browserLogLevel, aotProfileOutput, shardIndex, totalShards, context.GetCancellationToken());
			context.ExitCode = exitCode;
		});

		return rootCommand;
	}

	static int? ParseIntOrNull(string? value)
		=> int.TryParse(value, out var result) ? result : null;

	/// <summary>
	/// Waits for the test results, but stops waiting if the browser exits first (after a grace period for an in-flight
	/// results POST), otherwise a crashed browser would only be detected once the timeout elapses, or never with --timeout 0.
	/// </summary>
	/// <returns>The results, or null if none were received.</returns>
	internal static async Task<string?> WaitForResultsOrBrowserExitAsync(Task<string?> resultsTask, Task browserExitTask, TimeSpan gracePeriod, CancellationToken ct)
	{
		// browserExitTask is canceled (not completed) when ct is canceled: no grace period in that case.
		if (await Task.WhenAny(resultsTask, browserExitTask) == browserExitTask && browserExitTask.IsCompletedSuccessfully)
		{
			await Task.WhenAny(resultsTask, Task.Delay(gracePeriod, ct));
		}

		return resultsTask.IsCompleted ? await resultsTask : null;
	}

	/// <summary>
	/// Describes why the run did not complete, as the name and message of the failed test case written with the results of the completed tests.
	/// </summary>
	/// <param name="browserExitCode">The exit code of the browser if it exited before providing the results, null if it is still running.</param>
	/// <param name="runningTest">The test case that was running, if known.</param>
	internal static (string Name, string Message) DescribeIncompleteRun(bool isCanceled, int? browserExitCode, int timeoutSeconds, string? runningTest)
	{
		var (name, message) = (isCanceled, browserExitCode) switch
		{
			(true, _) => ("WasmRunner.Canceled", "Test execution was canceled"),
			(_, { } exitCode) => ("WasmRunner.BrowserExited", $"Browser exited with code {exitCode} before providing results"),
			_ => ("WasmRunner.Timeout", $"Test execution timed out after {timeoutSeconds} seconds"),
		};

		return (name, runningTest is null ? $"{message}." : $"{message}, while '{runningTest}' was running.");
	}

	/// <summary>
	/// Writes the results of the tests that completed before the run stopped, plus a failed test case describing why it did not complete,
	/// so that CI still gets a results file.
	/// </summary>
	static async Task WriteIncompleteRunResultsAsync(FileInfo output, TestRunProgress progress, string failureName, string failureMessage)
	{
		try
		{
			Log.Info($"Writing the results of the {progress.CompletedCount} completed test(s) and a '{failureName}' failure to {output.FullName}...");
			await File.WriteAllTextAsync(output.FullName, progress.ToNUnitXml(failureName, failureMessage), CancellationToken.None);
		}
		// Other (unexpected) exceptions are reported by RunTests, which also returns 1
		catch (IOException ex)
		{
			Log.Error($"Failed to write the results to {output.FullName}: {ex.Message}");
		}
		catch (UnauthorizedAccessException ex)
		{
			Log.Error($"Failed to write the results to {output.FullName}: {ex.Message}");
		}
	}

	static async Task<int> RunTests(
		DirectoryInfo appPath,
		FileInfo output,
		string? filter,
		int timeoutSeconds,
		int port,
		bool headless,
		FileInfo? browserPathOverride,
		string[] additionalBrowserArgs,
		string[] queryParams,
		string browserLogLevel,
		FileInfo? aotProfileOutput,
		int? shardIndex,
		int? totalShards,
		CancellationToken cancellationToken)
	{
		// System.CommandLine (beta4) only handles SIGTERM (e.g. docker stop, a canceled CI job) through AppDomain.ProcessExit,
		// which does not keep the runner alive on Linux: cancel the run like Ctrl+C instead, so that the results are still written.
		using var terminationCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		using var sigtermRegistration = PosixSignalRegistration.Create(PosixSignal.SIGTERM, context =>
		{
			context.Cancel = true; // The runner exits once the results are written
			Log.Warning("Received SIGTERM, canceling the test execution...");
			try
			{
				terminationCts.Cancel();
			}
			catch (ObjectDisposedException)
			{
				// Received while the run was completing
			}
		});
		cancellationToken = terminationCts.Token;

		AnsiConsole.MarkupLine("[bold blue]Uno Platform WASM Runtime Tests Runner[/]");
		AnsiConsole.WriteLine();
		Log.Detail("App path", appPath.FullName);
		Log.Detail("Output", output.FullName);
		Log.Detail("Filter", filter ?? "(none)");
		Log.Detail("Timeout", timeoutSeconds == 0 ? "(never)" : $"{timeoutSeconds}s");
		Log.Detail("Headless", headless.ToString());
		Log.Detail("Browser log level", browserLogLevel);
		if (aotProfileOutput is not null)
		{
			Log.Detail("AOT profile output", aotProfileOutput.FullName);
		}
		if (browserPathOverride is not null)
		{
			Log.Detail("Browser path", browserPathOverride.FullName);
		}
		if (additionalBrowserArgs.Length > 0)
		{
			Log.Detail("Browser args", string.Join(" ", additionalBrowserArgs));
		}
		if (queryParams.Length > 0)
		{
			Log.Detail("Query params", string.Join(" ", queryParams));
		}
		AnsiConsole.WriteLine();

		if (!appPath.Exists)
		{
			Log.Error($"App path does not exist: {appPath.FullName}");
			return 1;
		}

		// Verify index.html exists
		var indexPath = Path.Combine(appPath.FullName, "index.html");
		if (!File.Exists(indexPath))
		{
			Log.Error($"index.html not found at: {indexPath}");
			AnsiConsole.MarkupLine("[yellow]Contents of app directory:[/]");
			foreach (var file in Directory.GetFiles(appPath.FullName).Take(20))
			{
				AnsiConsole.MarkupLine($"  [grey]{Markup.Escape(Path.GetFileName(file))}[/]");
			}
			foreach (var dir in Directory.GetDirectories(appPath.FullName).Take(10))
			{
				AnsiConsole.MarkupLine($"  [blue]{Markup.Escape(Path.GetFileName(dir))}/[/]");
			}
			return 1;
		}
		Log.Success($"Found index.html ({new FileInfo(indexPath).Length} bytes)");

		// Ensure output directory exists
		output.Directory?.Create();

		// Start HTTP server
		using var server = new TestServer(appPath.FullName, port);

		// Inject environment variables into uno-config.js
		// This is the primary mechanism for passing test configuration to the WASM app
		// Note: URL query parameters are also passed for backward compatibility,
		// but Uno WASM doesn't automatically map them to Environment.GetEnvironmentVariable()
		var testConfig = string.IsNullOrEmpty(filter) ? "true" : filter;
		var serverPort = await server.StartAsync();

		// Now that we know the port, set up the injected environment variables
		var injectedEnvVars = new Dictionary<string, string>
		{
			["UNO_RUNTIME_TESTS_RUN_TESTS"] = testConfig,
			["UNO_RUNTIME_TESTS_OUTPUT_URL"] = $"http://localhost:{serverPort}/results",
			// The app streams the results to this URL while the tests are running, so they can be written even if the run doesn't complete
			["UNO_RUNTIME_TESTS_PROGRESS_URL"] = $"http://localhost:{serverPort}/progress"
		};

		// If AOT profile output is requested, configure the profile extraction URL
		if (aotProfileOutput is not null)
		{
			injectedEnvVars["UNO_RUNTIME_TESTS_AOT_PROFILE_OUTPUT_URL"] = $"http://localhost:{serverPort}/aot-profile";
		}

		// Resolve sharding configuration: CLI args > env vars > Azure Pipelines vars
		var resolvedShardIndex = shardIndex
			?? ParseIntOrNull(Environment.GetEnvironmentVariable("UNO_RUNTIME_TESTS_SHARD_INDEX"))
			?? ParseIntOrNull(Environment.GetEnvironmentVariable("SYSTEM_JOBPOSITIONINPHASE"));

		var resolvedTotalShards = totalShards
			?? ParseIntOrNull(Environment.GetEnvironmentVariable("UNO_RUNTIME_TESTS_TOTAL_SHARDS"))
			?? ParseIntOrNull(Environment.GetEnvironmentVariable("SYSTEM_TOTALJOBSINPHASE"));

		if (resolvedShardIndex is not null && resolvedTotalShards is not null)
		{
			injectedEnvVars["UNO_RUNTIME_TESTS_SHARD_INDEX"] = resolvedShardIndex.Value.ToString();
			injectedEnvVars["UNO_RUNTIME_TESTS_TOTAL_SHARDS"] = resolvedTotalShards.Value.ToString();
			Log.Detail("Shard index", $"{resolvedShardIndex}/{resolvedTotalShards}");
		}

		server.SetInjectedEnvironmentVariables(injectedEnvVars);

		Log.Success($"Server started on port {serverPort}");

		// Build the test URL with parameters (for backward compatibility and debugging)
		// Add cache-busting parameter to bypass service worker caching
		var cacheBuster = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
		var testUrlBuilder = new StringBuilder();
		testUrlBuilder.Append($"http://localhost:{serverPort}/");
		testUrlBuilder.Append($"?_cb={cacheBuster}"); // Cache buster
		testUrlBuilder.Append($"&UNO_RUNTIME_TESTS_RUN_TESTS={Uri.EscapeDataString(testConfig)}");
		testUrlBuilder.Append($"&UNO_RUNTIME_TESTS_OUTPUT_URL={Uri.EscapeDataString($"http://localhost:{serverPort}/results")}");
		testUrlBuilder.Append($"&UNO_RUNTIME_TESTS_PROGRESS_URL={Uri.EscapeDataString($"http://localhost:{serverPort}/progress")}");

		// Add sharding query parameters for backward compatibility
		if (resolvedShardIndex is not null && resolvedTotalShards is not null)
		{
			testUrlBuilder.Append($"&UNO_RUNTIME_TESTS_SHARD_INDEX={resolvedShardIndex}");
			testUrlBuilder.Append($"&UNO_RUNTIME_TESTS_TOTAL_SHARDS={resolvedTotalShards}");
		}

		// Add any additional query parameters
		foreach (var param in queryParams)
		{
			var separatorIndex = param.IndexOf('=');
			if (separatorIndex > 0)
			{
				var key = param[..separatorIndex];
				var value = param[(separatorIndex + 1)..];
				testUrlBuilder.Append($"&{Uri.EscapeDataString(key)}={Uri.EscapeDataString(value)}");
			}
			else
			{
				Log.Warning($"Invalid query parameter format '{param}' (expected key=value), skipping");
			}
		}

		var testUrl = testUrlBuilder.ToString();
		Log.Detail("Test URL", testUrl);

		// Find and launch browser
		string? browserPath;
		if (browserPathOverride is not null)
		{
			if (!browserPathOverride.Exists)
			{
				Log.Error($"Specified browser path does not exist: {browserPathOverride.FullName}");
				return 1;
			}
			browserPath = browserPathOverride.FullName;
		}
		else
		{
			browserPath = BrowserDetection.FindChromiumBrowser();
			if (browserPath is null)
			{
				Log.Error("No Chromium-based browser found.");
				AnsiConsole.MarkupLine("[yellow]Please install Chromium/Chrome or run:[/] [green]npx playwright install chromium[/]");
				AnsiConsole.MarkupLine("[grey]Searched locations:[/]");
				AnsiConsole.MarkupLine("[grey]  - PLAYWRIGHT_BROWSERS_PATH environment variable[/]");
				AnsiConsole.MarkupLine("[grey]  - Standard Playwright browser cache locations[/]");
				AnsiConsole.MarkupLine("[grey]  - System-installed browsers (chromium, google-chrome, etc.)[/]");
				return 1;
			}
		}

		Log.Detail("Browser", browserPath);

		// Build browser arguments
		// Create a unique temp directory for each run to ensure fresh browser state (no cached data)
		var tempUserDataDir = Path.Combine(Path.GetTempPath(), $"uno-wasm-runner-{Guid.NewGuid():N}");
		Directory.CreateDirectory(tempUserDataDir);

		var browserArgs = new List<string>
		{
			testUrl,
			$"--user-data-dir={tempUserDataDir}", // Fresh profile for each run to avoid cached data
			"--no-first-run",
			"--no-default-browser-check",
			"--disable-background-networking",
			"--disable-sync",
			"--disable-translate",
			"--disable-extensions",
			"--disable-infobars",
			"--disable-popup-blocking",
			"--disable-features=TranslateUI", // Don't disable ServiceWorker as it might cause issues
			"--autoplay-policy=no-user-gesture-required",
			"--no-sandbox", // Required for CI environments (GitHub Actions, Docker, etc.)
			"--disable-dev-shm-usage", // Use /tmp instead of /dev/shm (helps in containerized environments)
			"--disable-application-cache", // Disable application cache
			"--disk-cache-size=0", // No disk cache
			"--do-not-de-elevate" // Windows: don't relaunch de-elevated when running as admin, so the browser stays our child process
		};

		// Add Chrome logging flags based on browser log level
		if (browserLogLevel == "verbose")
		{
			browserArgs.Add("--enable-logging=stderr");
			browserArgs.Add("--v=1");
		}

		if (headless)
		{
			browserArgs.Add("--headless=new");
		}

		// Add any additional browser arguments from CLI
		browserArgs.AddRange(additionalBrowserArgs);

		Log.Info($"Launching browser with {browserArgs.Count} arguments...");

		// Create cancellation token for timeout and cancellation (Ctrl+C / SIGTERM)
		using var cts = RunnerTimeout.CreateCancellationTokenSource(timeoutSeconds, cancellationToken);
		var ct = cts.Token;

		Process? browserProcess = null;
		try
		{
			browserProcess = Process.Start(new ProcessStartInfo
			{
				FileName = browserPath,
				Arguments = string.Join(" ", browserArgs),
				UseShellExecute = false,
				RedirectStandardOutput = true,
				RedirectStandardError = true
			});

			if (browserProcess is null)
			{
				Log.Error("Failed to start browser process");
				return 1;
			}

			Log.Success($"Browser started (PID: {browserProcess.Id})");

			// Log browser stdout asynchronously (only for verbose level)
			_ = Task.Run(async () =>
			{
				while (!browserProcess.HasExited && !ct.IsCancellationRequested)
				{
					var line = await browserProcess.StandardOutput.ReadLineAsync(ct);
					if (line is not null && browserLogLevel == "verbose")
					{
						Log.Browser("stdout", line);
					}
				}
			}, ct);

			// Log browser stderr asynchronously (for verbose and minimal levels)
			_ = Task.Run(async () =>
			{
				while (!browserProcess.HasExited && !ct.IsCancellationRequested)
				{
					var line = await browserProcess.StandardError.ReadLineAsync(ct);
					if (line is not null && browserLogLevel != "none")
					{
						Log.Browser("stderr", line);
					}
				}
			}, ct);

			// Wait for results, but also monitor if browser exits early
			Log.Info(timeoutSeconds == 0 ? "Waiting for test results (no timeout)..." : $"Waiting for test results (timeout: {timeoutSeconds}s)...");
			AnsiConsole.WriteLine();

			// Start a task to monitor browser exit
			var browserExitTask = Task.Run(async () =>
			{
				await browserProcess.WaitForExitAsync(ct);
				Log.Warning($"Browser process exited with code: {browserProcess.ExitCode}");
			}, ct);

			// Start a task to periodically log status
			var statusLogTask = Task.Run(async () =>
			{
				var startTime = DateTime.UtcNow;
				var lastRequestCount = 0;
				while (!ct.IsCancellationRequested)
				{
					await Task.Delay(TimeSpan.FromSeconds(30), ct);
					var elapsed = DateTime.UtcNow - startTime;
					var currentRequests = server.RequestCount;
					var newRequests = currentRequests - lastRequestCount;
					lastRequestCount = currentRequests;
					var runningTest = server.Progress.RunningTest is { } name ? $" | running: {name}" : "";
					Log.Status($"{elapsed.TotalSeconds:F0}s elapsed | {currentRequests} requests (+{newRequests}) | {server.Progress.CompletedCount} test results received{runningTest} | browser: {(browserProcess.HasExited ? "exited" : "running")}");
				}
			}, ct);

			var results = await WaitForResultsOrBrowserExitAsync(server.WaitForResultsAsync(ct), browserExitTask, BrowserExitGracePeriod, ct);

			if (results is null)
			{
				AnsiConsole.WriteLine();
				Log.Error($"No results received");
				AnsiConsole.MarkupLine($"[grey]Total HTTP requests received:[/] [yellow]{server.RequestCount}[/]");

				// Checked first: on Linux/macOS, Ctrl+C also terminates the browser (same process group)
				var isCanceled = cancellationToken.IsCancellationRequested;
				int? browserExitCode = !isCanceled && browserProcess.HasExited ? browserProcess.ExitCode : null;
				var runningTest = server.Progress.RunningTest;
				var (failureName, failureMessage) = DescribeIncompleteRun(isCanceled, browserExitCode, timeoutSeconds, runningTest);

				if (isCanceled)
				{
					Log.Warning(failureMessage);
				}
				else
				{
					Log.Error(failureMessage);
					if (browserExitCode is not null && browserPathOverride is not null)
					{
						Log.Warning("--browser-path must point to the browser executable, not to a launcher that exits after starting it");
					}
					else if (browserExitCode is null)
					{
						Log.Warning("Browser is still running - possible hang or navigation failure");
					}
				}

				await WriteIncompleteRunResultsAsync(output, server.Progress, failureName, failureMessage);
				return 1;
			}

			AnsiConsole.WriteLine();

			// Write results to output file
			Log.Info($"Writing results to {output.FullName}...");
			await File.WriteAllTextAsync(output.FullName, results, CancellationToken.None); // Results are received, don't truncate them on cancellation

			// If AOT profile output is requested, wait for and save the profile data
			if (aotProfileOutput is not null)
			{
				Log.Info("Waiting for AOT profile data...");
				using var profileCts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
				using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, profileCts.Token);

				try
				{
					var profileData = await server.WaitForAotProfileAsync(linkedCts.Token);
					cancellationToken.ThrowIfCancellationRequested(); // Canceled (e.g. Ctrl+C), not a missing profile
					if (profileData is not null && profileData.Length > 0)
					{
						aotProfileOutput.Directory?.Create();
						await File.WriteAllBytesAsync(aotProfileOutput.FullName, profileData, ct);
						Log.Success($"AOT profile saved to {aotProfileOutput.FullName} ({profileData.Length} bytes)");
					}
					else
					{
						Log.Warning("No AOT profile data available. Ensure the app was built with WasmShellGenerateAOTProfile=true");
					}
				}
				catch (OperationCanceledException) when (profileCts.IsCancellationRequested)
				{
					Log.Warning("AOT profile extraction timed out after 30 seconds");
				}
			}

			// Parse results to determine exit code
			var hasFailures = results.Contains("result=\"Failed\"") || results.Contains("\"TestResult\":\"Failed\"");
			var exitCodeFromResults = hasFailures ? 1 : 0;

			if (hasFailures)
			{
				AnsiConsole.MarkupLine($"[red]Tests completed with failures (exit code {exitCodeFromResults})[/]");
			}
			else
			{
				AnsiConsole.MarkupLine($"[green]Tests completed successfully![/]");
			}
			return exitCodeFromResults;
		}
		catch (OperationCanceledException) when (ct.IsCancellationRequested)
		{
			AnsiConsole.WriteLine();
			if (cancellationToken.IsCancellationRequested)
			{
				Log.Warning("Test execution was canceled");
			}
			else
			{
				Log.Error($"Test execution timed out after {timeoutSeconds} seconds");
			}
			AnsiConsole.MarkupLine($"[grey]Total HTTP requests received:[/] [yellow]{server.RequestCount}[/]");
			return 2;
		}
		catch (Exception ex)
		{
			Log.Error(ex.Message);
			return 1;
		}
		finally
		{
			// Clean up browser process
			if (browserProcess is not null && !browserProcess.HasExited)
			{
				try
				{
					browserProcess.Kill(entireProcessTree: true);
					await browserProcess.WaitForExitAsync();
				}
				catch
				{
					// Ignore errors during cleanup
				}
			}
			browserProcess?.Dispose();
		}
	}
}

/// <summary>
/// Simple HTTP server that serves the WASM app and receives test results.
/// </summary>
internal sealed class TestServer : IDisposable
{
	private readonly string _appPath;
	private readonly int _requestedPort;
	private readonly HttpListener _listener;
	private readonly TaskCompletionSource<string> _resultsTcs = new();
	private readonly TaskCompletionSource<byte[]?> _aotProfileTcs = new();
	private CancellationTokenSource? _serverCts;
	private Task? _serverTask;
	private int _requestCount;
	private Dictionary<string, string>? _injectedEnvVars;

	public int RequestCount => _requestCount;

	/// <summary>
	/// Gets the test results streamed by the app while the tests are running.
	/// </summary>
	public TestRunProgress Progress { get; } = new();

	public TestServer(string appPath, int port)
	{
		_appPath = appPath;
		_requestedPort = port;
		_listener = new HttpListener();
	}

	/// <summary>
	/// Sets environment variables to inject into the uno-config.js when served.
	/// This allows the WASM app to read test configuration via Environment.GetEnvironmentVariable().
	/// </summary>
	public void SetInjectedEnvironmentVariables(Dictionary<string, string> envVars)
	{
		_injectedEnvVars = envVars;
	}

	public async Task<int> StartAsync()
	{
		// Find an available port if not specified
		var port = _requestedPort == 0 ? FindAvailablePort() : _requestedPort;

		_listener.Prefixes.Add($"http://localhost:{port}/");
		_listener.Start();

		_serverCts = new CancellationTokenSource();
		_serverTask = RunServerAsync(_serverCts.Token);

		return port;
	}

	private static int FindAvailablePort()
	{
		using var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
		listener.Start();
		var port = ((IPEndPoint)listener.LocalEndpoint).Port;
		listener.Stop();
		return port;
	}

	private async Task RunServerAsync(CancellationToken ct)
	{
		while (!ct.IsCancellationRequested)
		{
			try
			{
				var context = await _listener.GetContextAsync().WaitAsync(ct);
				_ = HandleRequestAsync(context);
			}
			catch (OperationCanceledException) when (ct.IsCancellationRequested)
			{
				break;
			}
			catch (Exception ex)
			{
				Log.ServerError($"Error handling request: {ex.Message}");
			}
		}
	}

	private async Task HandleRequestAsync(HttpListenerContext context)
	{
		var request = context.Request;
		var response = context.Response;

		var count = Interlocked.Increment(ref _requestCount);
		var isProgress = request.HttpMethod == "POST" && request.Url?.AbsolutePath == "/progress";
		if (!isProgress) // Up to one per test: summarized by the periodic status instead
		{
			Log.Server($"#{count} {request.HttpMethod} {request.Url?.AbsolutePath}");
		}

		try
		{
			if (isProgress)
			{
				using var reader = new StreamReader(request.InputStream, Encoding.UTF8);
				var update = await reader.ReadToEndAsync();
				try
				{
					Progress.Apply(update);
					response.StatusCode = 200;
				}
				catch (JsonException ex)
				{
					Log.ServerError($"Invalid test progress update: {ex.Message}");
					response.StatusCode = 400;
				}
			}
			else if (request.HttpMethod == "POST" && request.Url?.AbsolutePath == "/results")
			{
				// Receive test results
				using var reader = new StreamReader(request.InputStream, Encoding.UTF8);
				var results = await reader.ReadToEndAsync();

				AnsiConsole.MarkupLine($"[magenta][[Server]][/] [green]Received test results ({results.Length} bytes)[/]");
				_resultsTcs.TrySetResult(results);

				response.StatusCode = 200;
				response.ContentType = "text/plain";
				var responseBytes = "OK"u8.ToArray();
				await response.OutputStream.WriteAsync(responseBytes);
			}
			else if (request.HttpMethod == "POST" && request.Url?.AbsolutePath == "/aot-profile")
			{
				// Receive AOT profile data (binary)
				using var ms = new MemoryStream();
				await request.InputStream.CopyToAsync(ms);
				var profileData = ms.ToArray();

				if (profileData.Length > 0)
				{
					AnsiConsole.MarkupLine($"[magenta][[Server]][/] [green]Received AOT profile data ({profileData.Length} bytes)[/]");
					_aotProfileTcs.TrySetResult(profileData);
				}
				else
				{
					AnsiConsole.MarkupLine($"[magenta][[Server]][/] [yellow]Received empty AOT profile data[/]");
					_aotProfileTcs.TrySetResult(null);
				}

				response.StatusCode = 200;
				response.ContentType = "text/plain";
				var responseBytes = "OK"u8.ToArray();
				await response.OutputStream.WriteAsync(responseBytes);
			}
			else if (request.HttpMethod == "GET")
			{
				// Serve static files
				await ServeStaticFileAsync(request, response);
			}
			else
			{
				response.StatusCode = 404;
			}
		}
		catch (Exception ex)
		{
			Log.ServerError(ex.Message);
			response.StatusCode = 500;
		}
		finally
		{
			response.Close();
		}
	}

	private async Task ServeStaticFileAsync(HttpListenerRequest request, HttpListenerResponse response)
	{
		var path = request.Url?.AbsolutePath ?? "/";
		if (path == "/")
		{
			path = "/index.html";
		}

		// Security: prevent directory traversal
		var safePath = Path.GetFullPath(Path.Combine(_appPath, path.TrimStart('/')));
		if (!safePath.StartsWith(_appPath))
		{
			response.StatusCode = 403;
			return;
		}

		if (!File.Exists(safePath))
		{
			response.StatusCode = 404;
			return;
		}

		var extension = Path.GetExtension(safePath).ToLowerInvariant();
		response.ContentType = extension switch
		{
			".html" => "text/html",
			".js" => "application/javascript",
			".wasm" => "application/wasm",
			".css" => "text/css",
			".json" => "application/json",
			".png" => "image/png",
			".jpg" or ".jpeg" => "image/jpeg",
			".svg" => "image/svg+xml",
			".ico" => "image/x-icon",
			".dat" => "application/octet-stream",
			".clr" => "application/octet-stream",
			".dll" => "application/octet-stream",
			".pdb" => "application/octet-stream",
			".blat" => "application/octet-stream",
			_ => "application/octet-stream"
		};

		// Add CORS headers for WASM
		response.AddHeader("Cross-Origin-Opener-Policy", "same-origin");
		response.AddHeader("Cross-Origin-Embedder-Policy", "require-corp");

		byte[] content;
		var fileName = Path.GetFileName(safePath);

		// If this is uno-config.js and we have injected environment variables, modify the content
		// Also add aggressive no-cache headers to prevent service worker from serving stale config
		if (fileName == "uno-config.js" && _injectedEnvVars?.Count > 0)
		{
			// Add aggressive no-cache headers to prevent service worker from serving stale config
			response.AddHeader("Cache-Control", "no-store, no-cache, must-revalidate, max-age=0");
			response.AddHeader("Pragma", "no-cache");
			response.AddHeader("Expires", "0");

			var originalContent = await File.ReadAllTextAsync(safePath);
			var modifiedContent = InjectEnvironmentVariables(originalContent);
			content = Encoding.UTF8.GetBytes(modifiedContent);
			Log.Server("Injected environment variables into uno-config.js");
		}
		else
		{
			content = await File.ReadAllBytesAsync(safePath);
		}

		response.ContentLength64 = content.Length;
		await response.OutputStream.WriteAsync(content);
	}

	/// <summary>
	/// Injects environment variables into the uno-config.js content.
	/// </summary>
	private string InjectEnvironmentVariables(string configContent)
	{
		if (_injectedEnvVars is null || _injectedEnvVars.Count == 0)
		{
			return configContent;
		}

		// Build JavaScript code to add environment variables
		var sb = new StringBuilder();
		sb.AppendLine();
		sb.AppendLine("// Injected by WASM Runtime Tests Runner");
		foreach (var kvp in _injectedEnvVars)
		{
			// Escape the value for JavaScript string
			var escapedValue = kvp.Value.Replace("\\", "\\\\").Replace("\"", "\\\"");
			sb.AppendLine($"config.environmentVariables[\"{kvp.Key}\"] = \"{escapedValue}\";");
		}

		// Find the export statement and insert before it
		var exportIndex = configContent.LastIndexOf("export { config };");
		if (exportIndex >= 0)
		{
			return configContent.Insert(exportIndex, sb.ToString());
		}

		// Fallback: append to the end
		return configContent + sb.ToString();
	}

	public async Task<string?> WaitForResultsAsync(CancellationToken ct)
	{
		try
		{
			return await _resultsTcs.Task.WaitAsync(ct);
		}
		catch (OperationCanceledException)
		{
			return null;
		}
	}

	public async Task<byte[]?> WaitForAotProfileAsync(CancellationToken ct)
	{
		try
		{
			return await _aotProfileTcs.Task.WaitAsync(ct);
		}
		catch (OperationCanceledException)
		{
			return null;
		}
	}

	public void Dispose()
	{
		_serverCts?.Cancel();
		_listener.Stop();
		_listener.Close();
	}
}
