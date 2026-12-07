#if !IS_UNO_RUNTIMETEST_PROJECT
#pragma warning disable
#endif

#if !UNO_RUNTIMETESTS_DISABLE_EMBEDDEDRUNNER
#nullable enable

using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.Core;
using Windows.UI.Core;

#if USE_UNO_HOT_TESTING
using Uno.HotTesting.UI;
using Uno.UI.RuntimeTests.Engine;
namespace Uno.HotTesting;
#else // !USE_UNO_HOT_TESTING
namespace Uno.UI.RuntimeTests.Engine;
#endif // USE_UNO_HOT_TESTING

/// <summary>
/// A runtime-test runner that is embedded in applications that are referencing the runtime-test engine package.
/// </summary>
/// <remarks>
/// This class is intended to be used only by the the test engine itself and should not be used by applications.
/// API contract is not guaranteed and might change in future releases.
/// </remarks>
internal static partial class RuntimeTestEmbeddedRunner
{
	private enum TestResultKind
	{
		NUnit = 0,
		UnoRuntimeTests,
	}

#pragma warning disable CA2255 // The 'ModuleInitializer' attribute is only intended to be used in application code or advanced source generator scenarios
	[ModuleInitializer]
#pragma warning restore CA2255
	public static void AutoStartTests()
	{
		Trace("Initializing runtime-tests module.");

		if (GetConfigValue("UNO_RUNTIME_TESTS_RUN_TESTS") is { } testsConfig)
		{
			var outputPath = GetConfigValue("UNO_RUNTIME_TESTS_OUTPUT_PATH");
			var outputUrl = GetConfigValue("UNO_RUNTIME_TESTS_OUTPUT_URL");

			// At least one output destination must be configured
			if (string.IsNullOrEmpty(outputPath) && string.IsNullOrEmpty(outputUrl))
			{
				Trace("Application has not been configured with output destination, aborting runtime-test embedded runner.");
				return;
			}

			if (bool.TryParse(testsConfig, out var runTests))
			{
				if (runTests)
				{
					testsConfig = string.Empty; // Do not treat "true" as a filter.
				}
				else
				{
					Trace("Application has been configured to **NOT** start runtime-test, aborting runtime-test embedded runner.");
					return;
				}
			}

			Trace($"Application configured to start runtime-tests (OutputPath={outputPath} | OutputUrl={outputUrl} | Config={testsConfig}).");

			var outputKind = Enum.TryParse<TestResultKind>(GetConfigValue("UNO_RUNTIME_TESTS_OUTPUT_KIND"), ignoreCase: true, out var kind)
				? kind
				: TestResultKind.NUnit;
			var isSecondaryApp = GetConfigValue("UNO_RUNTIME_TESTS_IS_SECONDARY_APP")?.ToLowerInvariant() switch
			{
				null => false,
				"false" => false,
				"0" => false,
				_ => true
			};

			_ = RunTestsAndExit(testsConfig, outputPath, outputUrl, outputKind, isSecondaryApp);
		}
		else
		{
			Trace("Application has not been configured to start runtime-test, aborting runtime-test embedded runner.");
		}
	}

	private static async Task RunTestsAndExit(string testsConfigRaw, string? outputPath, string? outputUrl, TestResultKind outputKind, bool isSecondaryApp)
	{
		var cts = new CancellationTokenSource();
		var exitCode = 0;

		try
		{
			Log("Waiting for app to init before running runtime-tests.");

#if !__WASM__
			// Console.CancelKeyPress is not supported in WebAssembly
#pragma warning disable CA1416 // Validate platform compatibility
			Console.CancelKeyPress += (_, _) => cts.Cancel(true);
#pragma warning restore CA1416 // Validate platform compatibility
#endif

			// Wait for the app to init it-self
			// On Skia/WebGPU, initialization can take longer due to GPU surface setup
			await Task.Delay(2000, cts.Token);

			// Wait for Application.Current to be available
			await WaitForCheckSafe(() => Application.Current is not null, ct: cts.Token, timeout: TimeSpan.FromSeconds(5));

			// OnLaunched() runs synchronously on the main thread during startup,
			// blocking the event loop until it returns. Dispatching at Idle priority ensures our
			// callback is queued after all Normal-priority startup work (including OnLaunched) has
			// completed, so Window.Current reflects the real window created there — not the spurious
			// one that Window.Current's getter creates via EnsureWindowCurrent() when _current is null.
			await WaitForIdle(cts.Token);

			// Wait for Window.Current to be available with a dispatcher
			await WaitForCheckSafe(() => Window.Current?.Dispatcher is not null, ct: cts.Token, timeout: TimeSpan.FromSeconds(30));

			// Try to wait for Window.Current to have content (app's OnLaunched to complete)
			// Re-check Window.Current each iteration as the app may create a new window
			// Note: On Skia WASM with WebGPU, the app's content might not be set immediately
			// In that case, we'll proceed anyway and set our own content
			if (!await WaitForCheckSafe(() => Window.Current?.Content is not null, ct: cts.Token, timeout: TimeSpan.FromSeconds(5), throwOnTimeout: false))
			{
				Log("Window.Current.Content is still null after timeout.");
			}

			// Final check with the latest Window.Current reference
			if (Window.Current is not { Dispatcher: { } } window)
			{
				throw new InvalidOperationException("Window.Current is null or does not have any valid dispatcher after waiting for content");
			}

			// If content is still null after waiting, log a warning but continue
			// We'll set our own content which should work
			if (window.Content is null)
			{
				Log("Window.Current.Content is still null after waiting - proceeding anyway (may be expected on Skia/WebGPU)");
			}

			Trace("Got window (and dispatcher), continuing runtime-test initialization on it.");

			// While the app init, parse the tests config
			var config =
				TryParseConfig(testsConfigRaw) ??
				new UnitTestEngineConfig { Filter = testsConfigRaw };

			// Apply sharding from env vars if not already set in JSON config
			config = ApplyShardingFromEnvironment(config);

			// Let continue on the dispatcher thread
			var tcs = new TaskCompletionSource();
			await window
				.Dispatcher
				.RunAsync(
					CoreDispatcherPriority.Normal,
					async () =>
					{
						try
						{
							Trace("Got dispatcher access, init the runtime-test engine.");

							await RunTests(window, config, outputPath, outputUrl, outputKind, isSecondaryApp, cts.Token);
							tcs.TrySetResult();
						}
						catch (OperationCanceledException) when (cts.IsCancellationRequested)
						{
							tcs.TrySetCanceled();
						}
						catch (Exception error)
						{
							tcs.TrySetException(error);
						}
					})
				.AsTask(cts.Token)
				.ConfigureAwait(false);

			await tcs.Task.ConfigureAwait(false);

			Log("Runtime-test completed, exiting app.");
		}
		catch (OperationCanceledException) when (cts.IsCancellationRequested)
		{
			LogError("Runtime-tests has been cancelled.");
			exitCode = -1;
		}
		catch (Exception error)
		{
			LogError("Failed to run runtime-test.");
			LogError(error.ToString());
			exitCode = 1;
		}
		finally
		{
			// note: on linux, Application.Exit actually returns and the code after still gets executed.
			// so we save the exit-code, and exit with it in the `finally` block.
			ExitApplication(exitCode);
		}
	}

	private static async Task RunTests(Window window, UnitTestEngineConfig config, string? outputPath, string? outputUrl, TestResultKind outputKind, bool isSecondaryApp, CancellationToken ct)
	{
		// Re-get the current window to ensure we have the active one
		// (the app may have created a new window after we captured the reference)
		window = Window.Current ?? window;
		Log($"RunTests: Using window={window}, Content={window.Content?.GetType().Name}");

		// Then override the app content by the test control
		Log("RunTests: Creating UnitTestsControl...");
		try
		{
			var engine = new UnitTestsControl { IsSecondaryApp = isSecondaryApp };

			// Stream the results while the tests are running, so the runner can still report them if the run doesn't complete
			if (!isSecondaryApp && GetConfigValue("UNO_RUNTIME_TESTS_PROGRESS_URL") is { Length: > 0 } progressUrl)
			{
				Log($"RunTests: Reporting the test progress to {progressUrl}.");
				var progress = new TestRunProgressReporter(progressUrl, typeof(UnitTestsControl).Assembly.GetName().Name);
				engine.TestCaseStarted = progress.OnTestCaseStarted;
				engine.TestCaseCompleted = progress.OnTestCaseCompleted;
			}

			Log("RunTests: UnitTestsControl created, setting as window content...");
			// Use Window.Current to ensure we're setting content on the active window
			var activeWindow = Window.Current ?? window;
			activeWindow.Content = engine;
			Log("RunTests: Waiting for UnitTestsControl to initialize...");

			// On Skia WASM with WebGPU, the Loaded event may not fire because the rendering
			// surface initialization happens asynchronously. Try waiting for Loaded first,
			// but fall back to a simple delay if it doesn't fire.
			try
			{
				// Short timeout - if Loaded fires, great; if not, we'll proceed anyway
				await WaitForLoadedWithTimeout(engine, TimeSpan.FromSeconds(5), ct);
				Log("RunTests: UnitTestsControl loaded successfully");
			}
			catch (TimeoutException)
			{
				// On Skia WASM, the Loaded event may never fire due to WebGPU initialization timing
				// Give the rendering surface time to initialize, then proceed
				Log("RunTests: UnitTestsControl.Loaded event did not fire (expected on Skia/WebGPU) - waiting for renderer...");
				await Task.Delay(3000, ct);  // Wait for WebGPU initialization
				Log("RunTests: Proceeding with test execution after renderer delay");
			}

			// Run the test !
			Log($"RunTests: Starting test execution ({config})");
			await engine.RunTests(ct, config).ConfigureAwait(false);
			Log("RunTests: Test execution completed");

			// Generate results content based on output kind
			string resultsContent;
			string contentType;
			switch (outputKind)
			{
				case TestResultKind.UnoRuntimeTests:
					resultsContent = JsonSerializer.Serialize(engine.Results);
					contentType = "application/json";
					break;

				default:
				case TestResultKind.NUnit:
					resultsContent = engine.NUnitTestResultsDocument;
					contentType = "application/xml";
					break;
			}

			// Save to file if path is configured (non-WASM platforms)
			if (!string.IsNullOrEmpty(outputPath))
			{
				Log($"Saving runtime-tests results to {outputPath}.");
				await File.WriteAllTextAsync(outputPath, resultsContent, Encoding.UTF8, ct);
			}

			// POST to URL if configured (WASM platform or dual output)
			if (!string.IsNullOrEmpty(outputUrl))
			{
				Log($"Posting runtime-tests results to {outputUrl}.");
				var success = await WasmTestResultReporter.PostResultsAsync(outputUrl, resultsContent, contentType, ct);
				if (!success)
				{
					LogError($"Failed to POST results to {outputUrl}");
				}
			}

			// Extract and POST AOT profile if configured (WASM only)
			await ExtractAndPostAotProfile(ct);
		}
		catch (Exception ex)
		{
			LogError($"RunTests: Exception during test execution: {ex}");
			throw;
		}
	}

	/// <summary>
	/// Extracts AOT profile data and POSTs it to the configured URL.
	/// This is only applicable on WASM platforms when the app was built with AOT profiling enabled.
	/// Supports both .NET WASM (WasmProfilers=aot) and Uno.Wasm.Bootstrap (WasmShellGenerateAOTProfile=true).
	/// </summary>
	private static async Task ExtractAndPostAotProfile(CancellationToken ct)
	{
		var aotProfileUrl = GetConfigValue("UNO_RUNTIME_TESTS_AOT_PROFILE_OUTPUT_URL");
		if (string.IsNullOrEmpty(aotProfileUrl))
		{
			return;
		}

#if __WASM__
		Log("Extracting AOT profile data...");

		try
		{
			// Try to call Uno.AotProfilerSupport.StopProfile() if available
			// This triggers the .NET runtime AOT profiler to dump its data
			try
			{
				var aotProfilerType = Type.GetType("Uno.AotProfilerSupport, Uno.Wasm.AotProfiler");
				if (aotProfilerType != null)
				{
					var stopProfileMethod = aotProfilerType.GetMethod("StopProfile", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
					if (stopProfileMethod != null)
					{
						Log("Calling Uno.AotProfilerSupport.StopProfile()...");
						stopProfileMethod.Invoke(null, null);
					}
				}
			}
			catch (Exception ex)
			{
				Trace($"Uno.AotProfilerSupport.StopProfile not available: {ex.Message}");
			}

			// Give a small delay for the profile data to be populated
			await Task.Delay(200, ct);

			// Extract AOT profile data via JavaScript interop
			// Check multiple possible locations for the profile data
			var profileBase64 = EvalJS(@"
				(function() {
					try {
						// Helper function to convert data to base64
						function toBase64(data) {
							if (!data || data.length === 0) return '';
							let binary = '';
							const bytes = new Uint8Array(data);
							const chunkSize = 8192;
							for (let i = 0; i < bytes.byteLength; i += chunkSize) {
								const chunk = bytes.subarray(i, Math.min(i + chunkSize, bytes.byteLength));
								binary += String.fromCharCode.apply(null, chunk);
							}
							return btoa(binary);
						}

						// Try .NET runtime INTERNAL.aotProfileData (populated after StopProfile)
						if (typeof getDotnetRuntime === 'function') {
							try {
								const runtime = getDotnetRuntime(0);
								if (runtime && runtime.INTERNAL && runtime.INTERNAL.aotProfileData) {
									const data = runtime.INTERNAL.aotProfileData;
									const result = toBase64(data);
									if (result) {
										console.log('Found AOT profile data in getDotnetRuntime().INTERNAL.aotProfileData (' + data.length + ' bytes)');
										return result;
									}
								}
							} catch (e) {
								console.debug('getDotnetRuntime failed:', e);
							}
						}

						// Try Uno.Wasm.Bootstrap Bootstrapper context
						if (globalThis.Uno && globalThis.Uno.WebAssembly && globalThis.Uno.WebAssembly.Bootstrapper) {
							const bootstrapper = globalThis.Uno.WebAssembly.Bootstrapper;
							// Try direct getAotProfileData method
							if (typeof bootstrapper.getAotProfileData === 'function') {
								try {
									const data = bootstrapper.getAotProfileData();
									const result = toBase64(data);
									if (result) {
										console.log('Found AOT profile data in Bootstrapper.getAotProfileData() (' + data.length + ' bytes)');
										return result;
									}
								} catch (e) {
									console.debug('getAotProfileData failed:', e);
								}
							}
							// Try internal context
							if (bootstrapper._context && bootstrapper._context.INTERNAL && bootstrapper._context.INTERNAL.aotProfileData) {
								const data = bootstrapper._context.INTERNAL.aotProfileData;
								const result = toBase64(data);
								if (result) {
									console.log('Found AOT profile data in Bootstrapper._context.INTERNAL.aotProfileData (' + data.length + ' bytes)');
									return result;
								}
							}
						}

						// Try Module.INTERNAL.aotProfileData
						if (globalThis.Module && globalThis.Module.INTERNAL && globalThis.Module.INTERNAL.aotProfileData) {
							const data = globalThis.Module.INTERNAL.aotProfileData;
							const result = toBase64(data);
							if (result) {
								console.log('Found AOT profile data in Module.INTERNAL.aotProfileData (' + data.length + ' bytes)');
								return result;
							}
						}

						// Try globalThis.aotProfileData (some runtimes expose it here)
						if (globalThis.aotProfileData) {
							const result = toBase64(globalThis.aotProfileData);
							if (result) {
								console.log('Found AOT profile data in globalThis.aotProfileData');
								return result;
							}
						}

						console.log('No AOT profile data found in any known location');
						return '';
					} catch (e) {
						console.error('Failed to extract AOT profile:', e);
						return '';
					}
				})()
			");

			if (string.IsNullOrEmpty(profileBase64))
			{
				Log("No AOT profile data available. Ensure the app was built with WasmProfilers=aot or WasmShellGenerateAOTProfile=true");
				// POST empty data to signal no profile was available
				await WasmTestResultReporter.PostBinaryAsync(aotProfileUrl, Array.Empty<byte>(), ct);
				return;
			}

			// Decode base64 to binary
			var profileData = Convert.FromBase64String(profileBase64);
			Log($"Extracted AOT profile data: {profileData.Length} bytes");

			// POST the binary data
			var success = await WasmTestResultReporter.PostBinaryAsync(aotProfileUrl, profileData, ct);
			if (success)
			{
				Log("Successfully posted AOT profile data");
			}
			else
			{
				LogError("Failed to POST AOT profile data");
			}
		}
		catch (Exception ex)
		{
			LogError($"Failed to extract AOT profile: {ex.Message}");
			// POST empty data to signal extraction failed
			try
			{
				await WasmTestResultReporter.PostBinaryAsync(aotProfileUrl, Array.Empty<byte>(), ct);
			}
			catch
			{
				// Ignore errors when posting empty profile
			}
		}
#else
		Log("AOT profile extraction is only supported on WASM platforms");
		// POST empty data to signal not supported
		await WasmTestResultReporter.PostBinaryAsync(aotProfileUrl, Array.Empty<byte>(), ct);
#endif
	}

	internal static void ExitApplication(int exitCode)
	{
		if (OperatingSystem.IsLinux())
		{
			// Use _exit() on Linux to bypass all cleanup handlers.
			// Application.Current.Exit() and Environment.Exit() both trigger
			// Skia/X11 cleanup that causes a segfault, making CI report exit code 139.
			// _exit() terminates immediately at the OS level without running finalizers.
			Log($"Exiting via _exit({exitCode})");
			LibcExit(exitCode);
		}
		else
		{
			Log($"Exiting via Environment.Exit({exitCode})");
			Environment.Exit(exitCode);
		}
	}

	[DllImport("libc", EntryPoint = "_exit")]
	private static extern void LibcExit(int status);

	/// <summary>
	/// Gets a configuration value from environment variables, or from URL query parameters on WASM.
	/// </summary>
	/// <remarks>
	/// On WebAssembly, URL query parameters are checked FIRST because they always contain
	/// the current server address. Environment variables from uno-config.js may be stale
	/// due to browser/service worker caching. For the output URL specifically, we always
	/// prefer the URL query parameter to ensure results are sent to the correct server.
	/// </remarks>
	internal static string? GetConfigValue(string name)
	{
#if __WASM__
		// On WASM, check URL query parameters FIRST for output URL to avoid stale cached values.
		// The uno-config.js environment variables may be cached by the browser or service worker
		// with an old server port, causing results to be sent to the wrong destination.
		if (name is "UNO_RUNTIME_TESTS_OUTPUT_URL" or "UNO_RUNTIME_TESTS_OUTPUT_PATH" or "UNO_RUNTIME_TESTS_PROGRESS_URL")
		{
			try
			{
				var js = $"(new URLSearchParams(window.location.search)).get('{name}') || ''";
				var urlValue = EvalJS(js);
				if (!string.IsNullOrEmpty(urlValue))
				{
					Trace($"Got config value from URL query param (preferred for output): {name}");
					return urlValue;
				}
			}
			catch (Exception ex)
			{
				Trace($"Failed to get URL query param '{name}': {ex.Message}");
			}
		}
#endif

		// Try environment variables (works on all platforms)
		// On WASM, the test runner injects these into uno-config.js
		var value = Environment.GetEnvironmentVariable(name);
		if (!string.IsNullOrEmpty(value))
		{
			return value;
		}

#if __WASM__
		// On WASM, also check URL query parameters as fallback for other config values
		try
		{
			// Use inline JavaScript to get query parameter
			var js = $"(new URLSearchParams(window.location.search)).get('{name}') || ''";
			value = EvalJS(js);
			if (!string.IsNullOrEmpty(value))
			{
				Trace($"Got config value from URL query param: {name}");
				return value;
			}
		}
		catch (Exception ex)
		{
			Trace($"Failed to get URL query param '{name}': {ex.Message}");
		}
#endif

		return null;
	}

	internal static async Task WaitForIdle(CancellationToken ct = default, TimeSpan timeout = default)
	{
		using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
		if (timeout != default)
		{
			cts.CancelAfter(timeout);
		}

		var dispatcherTask = CoreApplication.MainView.Dispatcher
			.RunAsync(CoreDispatcherPriority.Idle, () => { })
			.AsTask(cts.Token);

		await dispatcherTask.ConfigureAwait(false);
	}

	internal static async Task<bool> WaitForCheckSafe(
		Func<bool> condition,
		CancellationToken ct = default,
		TimeSpan? timeout = null,
		TimeSpan? cooldown = null, // cooldown between condition check
		int logWaitFrequency = 10, // how often "Still waiting for..." is logged per cooldown
		bool throwOnTimeout = true,
		[CallerArgumentExpression(nameof(condition))] string? expression = null)
	{
		var sw = Stopwatch.StartNew();
		expression = expression?.Split("=>", 2).Last().Trim() ?? "MISSING_EXPRESSION";

		for (int i = 0; ; i++)
		{
			// timing out
			if (sw.Elapsed > timeout)
			{
				if (TestSafe(condition))
				{
					Log($"Condition '{expression}' succeeded after {sw.Elapsed.TotalMilliseconds}ms");
					return true;
				}
				else if (throwOnTimeout)
				{
					throw new TimeoutException($"Timeout waiting for condition '{expression}' after {timeout.Value.TotalMilliseconds}ms");
				}
				else
				{
					Log($"Timeout waiting for condition '{expression}' after {timeout.Value.TotalMilliseconds}ms");
					return false;
				}
			}

			// throw for caller cancellation
			ct.ThrowIfCancellationRequested();

			// test
			if (TestSafe(condition))
			{
				Log($"Condition '{expression}' succeeded after {sw.Elapsed.TotalMilliseconds}ms");
				return true;
			}

			// wait
			if (i > 0 && i % logWaitFrequency == 0) Log($"Still waiting for condition '{expression}'... {sw.Elapsed.TotalMilliseconds}ms");
			await Task.Delay(cooldown ?? TimeSpan.FromMilliseconds(100), ct);
		}

		static bool TestSafe(Func<bool> condition)
		{
			try
			{
				if (condition())
				{
					return true;
				}
			}
			catch { }

			return false;
		}
	}

	/// <summary>
	/// Waits for a FrameworkElement to be loaded with a configurable timeout.
	/// </summary>
	/// <remarks>
	/// This is a custom implementation with a longer timeout than UIHelper.WaitForLoaded,
	/// needed for Skia/WebGPU initialization which can take longer than the default 1 second.
	/// </remarks>
	private static async Task WaitForLoadedWithTimeout(FrameworkElement element, TimeSpan timeout, CancellationToken ct)
	{
		if (element.IsLoaded)
		{
			return;
		}

		var tcs = new TaskCompletionSource<bool>();
		using var _ = ct.CanBeCanceled ? ct.Register(() => tcs.TrySetCanceled()) : default;

		void OnLoaded(object sender, RoutedEventArgs e)
		{
			element.Loaded -= OnLoaded;
			tcs.TrySetResult(true);
		}

		try
		{
			element.Loaded += OnLoaded;

			if (!element.IsLoaded)
			{
				var timeoutTask = Task.Delay(timeout);
				var completedTask = await Task.WhenAny(tcs.Task, timeoutTask);

				if (completedTask == timeoutTask)
				{
					throw new TimeoutException($"Failed to load element within {timeout}. IsLoaded={element.IsLoaded}");
				}

				// If the TCS completed due to cancellation (via ct registration), propagate it
				// instead of silently continuing.
				if (completedTask.IsCanceled)
				{
					ct.ThrowIfCancellationRequested();
				}
			}
		}
		finally
		{
			element.Loaded -= OnLoaded;
		}
	}

	internal static UnitTestEngineConfig? TryParseConfig(string? maybeJson)
	{
		if (maybeJson?.TrimStart()?.StartsWith('{') == true)
		{
			try
			{
				return JsonSerializer.Deserialize<UnitTestEngineConfig>(maybeJson);
			}
			catch { }
		}

		return null;
	}

	internal static UnitTestEngineConfig ApplyShardingFromEnvironment(UnitTestEngineConfig config)
	{
		// If sharding is already configured (e.g., from JSON config), don't override
		if (config.ShardIndex is not null && config.TotalShards is not null)
		{
			return config;
		}

		// Try explicit env vars first
		var shardIndexStr = GetConfigValue("UNO_RUNTIME_TESTS_SHARD_INDEX");
		var totalShardsStr = GetConfigValue("UNO_RUNTIME_TESTS_TOTAL_SHARDS");

		// Fallback to Azure Pipelines variables
		if (string.IsNullOrEmpty(shardIndexStr) || string.IsNullOrEmpty(totalShardsStr))
		{
			var azureIndex = GetConfigValue("SYSTEM_JOBPOSITIONINPHASE");
			var azureTotal = GetConfigValue("SYSTEM_TOTALJOBSINPHASE");

			if (!string.IsNullOrEmpty(azureIndex) && !string.IsNullOrEmpty(azureTotal))
			{
				shardIndexStr ??= azureIndex;
				totalShardsStr ??= azureTotal;
				Log($"Using Azure Pipelines sharding: JobPositionInPhase={azureIndex}, TotalJobsInPhase={azureTotal}");
			}
		}

		if (string.IsNullOrEmpty(shardIndexStr) || string.IsNullOrEmpty(totalShardsStr))
		{
			return config;
		}

		if (!int.TryParse(shardIndexStr, out var shardIndex) || !int.TryParse(totalShardsStr, out var totalShards))
		{
			LogError($"Invalid sharding configuration: ShardIndex='{shardIndexStr}', TotalShards='{totalShardsStr}'");
			return config;
		}

		if (totalShards < 1)
		{
			LogError($"TotalShards must be >= 1, got {totalShards}");
			return config;
		}

		// Convert 1-based (public API) to 0-based (internal)
		var zeroBasedIndex = shardIndex - 1;

		if (zeroBasedIndex < 0 || zeroBasedIndex >= totalShards)
		{
			LogError($"ShardIndex {shardIndex} (1-based) is out of range for TotalShards={totalShards}");
			return config;
		}

		Log($"Sharding enabled: shard {shardIndex}/{totalShards} (0-based index: {zeroBasedIndex})");

		return config with
		{
			ShardIndex = zeroBasedIndex,
			TotalShards = totalShards
		};
	}

	[Conditional("DEBUG")]
	private static void Trace(string text)
		=> Console.WriteLine(text);

	internal static void Log(string text)
		=> Console.WriteLine(text);

	internal static void LogError(string text)
		=> Console.Error.WriteLine(text);
#if __WASM__

	// Uno.Foundation.WebAssemblyRuntime only reaches app heads in Uno 7.0, and this file is also compiled into browserwasm libraries
	[System.Runtime.InteropServices.JavaScript.JSImport("globalThis.eval")]
	private static partial string? EvalJS(string code);
#endif
}
#endif