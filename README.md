# Uno.UI Runtime Tests Engine
Uno.UI Provides a in-app test runner for applications wanting to run unit tests in their target environment.

This engine uses the MSTest attributes to perform the discovery of tests.

### Supported features
- Running on or off the UI Thread
- Using Data Rows
- Running tests full screen
- Generating an nunit report for CI publishing
- [Test sharding](#test-sharding) for parallel CI execution

### Structure of the package

This package is built as a source package. It includes XAML files and cs files into the referencing project, making it independent from the Uno.UI version used by your project. It is built in such a way that Uno.UI itself can use this package while not referencing itself through nuget packages dependencies.

## Using the Runtime Tests Engine
- Add the [`Uno.UI.RuntimeTests.Engine`](https://www.nuget.org/packages/Uno.UI.RuntimeTests.Engine/) nuget package to the head projects.
- Add the following xaml to a page in your application:
    ```xml
    <Page xmlns:runtimetests="using:Uno.UI.RuntimeTests" ...>
        <runtimetests:UnitTestsControl />
    </Page>
    ```
- For `unoapp` (WinUI) solution only, add the following to the Windows head project:
    ```xml
    <PropertyGroup>
        <DefineConstants>$(DefineConstants);WINDOWS_WINUI</DefineConstants>
    </PropertyGroup>
    ```
    note: This should not be added to the Windows head project of an `unoapp-uwp` (UWP) solution.

The test control will appear on that page.

Write your tests as follows:
```csharp
[TestClass]
public class Given_MyClass
{
    [TestMethod]
    public async Task When_Condition()
    {
        // Use MSTests asserts or any other assertion frameworks
    }
}
```

## Interacting with content in a test
The right side of the Runtime Tests control can display actual controls created by tests.

To set content here, use the `UnitTestsUIContentHelper.Content` property:
```csharp
[TestClass]
public class Given_MyClass
{
    [TestMethod]
    public async Task When_Condition()
    {
        var SUT  = new TextBlock(); 
        UnitTestsUIContentHelper.Content = SUT;
        
        await UnitTestsUIContentHelper.WaitForIdle();
        // or await UnitTestsUIContentHelper.WaitForLoaded(SUT);
		
        // Use MSTests asserts or any other assertion frameworks
    }
}
```

### Using UnitTestsUIContentHelper in a separate assembly
If you want to use the `UnitTestsUIContentHelper` in a separate assembly, you will need to add the following clas to the separate project:

```csharp
public static class UnitTestsUIContentHelperProxy
{
	public static Action<UIElement?>? ContentSetter { get; set; }
	public static Func<UIElement?>? ContentGetter { get; set; }

	public static UIElement? Content 
    { 
        get => ContentGetter?.Invoke();
        set => ContentSetter?.Invoke(value);
    }
}
```

Then in the page that defines the `UnitTestsControl`, add the following:
```csharp
public MyPage()
{
    InitializeComponent();

	// Initialize the UnitTestsUIContentHelperProxy for the test assembly
    UnitTestsUIContentHelperProxy.ContentSetter = e => UnitTestsUIContentHelper.Content = e;
	UnitTestsUIContentHelperProxy.ContentGetter = () => UnitTestsUIContentHelper.Content;
}
```

## Attributes for handling UI specific behavior

The behavior of the test engine regarding tests can be altered using attributes.

### RequiresFullWindowAttribute
Placing this attribute on a test will switch the rendering of the test render zone to be full screen, allowing for certain kind of tests to be executed.

### RunsOnUIThreadAttribute
Placing this attribute on a test or test class will force the tests to run on the dispatcher. By default, tests run off of the dispatcher.

### InjectedPointerAttribute
This attribute configures the type of the pointer that is simulated when using helpers like `App.TapCoordinates()`. You can define the attribute more than once, the test will then be run for each configured type. When not defined, the test engine will use the common pointer type of the platform (touch for mobile OS like iOS and Android, mouse for browsers, skia and other desktop platforms).

## Placing tests in a separate assembly
- In your separated test assembly
	- Add a reference to the "Uno.UI.RuntimeTests.Engine" package
	- Then define the following in your `csproj`:
	   ```xml
		<PropertyGroup>
			<DefineConstants>$(DefineConstants);UNO_RUNTIMETESTS_DISABLE_UI</DefineConstants>
		</PropertyGroup>
	   ```

- In your test application
	- Add a reference to the "Uno.UI.RuntimeTests.Engine" package
	- Then define the following in your `csproj`:
	   ```xml
		<PropertyGroup>
			<DefineConstants>$(DefineConstants);UNO_RUNTIMETESTS_DISABLE_LIBRARY</DefineConstants>
		</PropertyGroup>
	   ```
	   
### Alternative method
Alternatively, if you have only limited needs, in your separated test assembly, add the following attributes code:
   ```csharp
   using System;
   using Windows.Devices.Input;

   namespace Uno.UI.RuntimeTests;

   public sealed class RequiresFullWindowAttribute : Attribute { }

   public sealed class RunsOnUIThreadAttribute : Attribute { }

   [AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
   public sealed class InjectedPointerAttribute : Attribute
   {
       public PointerDeviceType Type { get; }

       public InjectedPointerAttribute(PointerDeviceType type)
       {
           Type = type;
       }
   }
   ```
and define the following in your `csproj`:
  ```xml
   <PropertyGroup>
	<DefineConstants>$(DefineConstants);UNO_RUNTIMETESTS_DISABLE_UI</DefineConstants>
       <DefineConstants>$(DefineConstants);UNO_RUNTIMETESTS_DISABLE_INJECTEDPOINTERATTRIBUTE</DefineConstants>
       <DefineConstants>$(DefineConstants);UNO_RUNTIMETESTS_DISABLE_REQUIRESFULLWINDOWATTRIBUTE</DefineConstants>
       <DefineConstants>$(DefineConstants);UNO_RUNTIMETESTS_DISABLE_RUNSONUITHREADATTRIBUTE</DefineConstants>
   </PropertyGroup>
  ```
These attributes will ask for the runtime test engine to replace the ones defined by the `Uno.UI.RuntimeTests.Engine` package.

## Running the tests automatically during CI
When your application references the runtime-test engine, as soon as you start it with the following environment variables, the runtime-test engine will automatically run the tests on application startup and then kill the app.

* **UNO_RUNTIME_TESTS_RUN_TESTS**: This can be either
	* A json serialized [test configuration](https://github.com/unoplatform/uno.ui.runtimetests.engine/blob/main/src/Uno.UI.RuntimeTests.Engine.Library/Engine/UnitTestEngineConfig.cs) (use `{}` to run with default configuration);
 	* A filter string.
* **UNO_RUNTIME_TESTS_OUTPUT_PATH**: This is the output path of the test result file

You can also define some other configuration variables:

* **UNO_RUNTIME_TESTS_OUTPUT_KIND**: Selects the kind of the test result file, possible values are `NUnit` (default) or `UnoRuntimeTests` (cf. [`TestResultKind`](https://github.com/unoplatform/uno.ui.runtimetests.engine/blob/main/src/Uno.UI.RuntimeTests.Engine.Library/Engine/ExternalRunner/RuntimeTestEmbeddedRunner.cs#L41))
* **UNO_RUNTIME_TESTS_OUTPUT_URL**: (For WebAssembly) An HTTP endpoint URL where results will be POSTed instead of written to a file. This is required for WASM targets since they cannot write files to disk.
* **UNO_RUNTIME_TESTS_SHARD_INDEX**: 1-based index of the current shard (1 to N). Used for splitting tests across parallel CI jobs. See [Test Sharding](#test-sharding) below.
* **UNO_RUNTIME_TESTS_TOTAL_SHARDS**: Total number of shards. Must be provided together with `UNO_RUNTIME_TESTS_SHARD_INDEX`.

Currently, the easiest way to run runtime-tests on the CI is using the Desktop (Skia) target. Here is an example of a GitHub Actions workflow:

```yaml
jobs:
  runtime-tests:
    runs-on: ubuntu-latest

    steps:
    - uses: actions/checkout@v4

    - name: Setup .NET
      uses: actions/setup-dotnet@v4
      with:
        dotnet-version: '9.0.x'  # Or your target .NET version

    - name: Run uno-check
      run: |
        dotnet tool install -g uno.check
        uno-check --target linux --fix --non-interactive --ci

    - name: Build Runtime Tests app
      run: dotnet build src/MyApp/MyApp.csproj -c Release -f net9.0-desktop

    - name: Run Runtime Tests
      run: |
        mkdir -p test-results
        xvfb-run --auto-servernum --server-args='-screen 0 1280x1024x24' \
          dotnet src/MyApp/bin/Release/net9.0-desktop/MyApp.dll
      env:
        UNO_RUNTIME_TESTS_RUN_TESTS: '{}'
        UNO_RUNTIME_TESTS_OUTPUT_PATH: 'test-results/runtime-tests.xml'

    - name: Publish Test Results
      uses: dorny/test-reporter@v1
      if: always()
      with:
        name: Runtime Tests
        path: test-results/runtime-tests.xml
        reporter: dotnet-nunit
        fail-on-error: true
```

Here is the equivalent Azure DevOps pipeline configuration:

```yaml
jobs:
- job: Runtime_Tests
  displayName: 'Runtime Tests - Desktop'
  timeoutInMinutes: 60

  pool:
    vmImage: 'ubuntu-latest'

  variables:
    NUGET_PACKAGES: $(build.sourcesdirectory)/.nuget

  steps:
  - checkout: self
    clean: true

  - task: UseDotNet@2
    displayName: 'Use .NET'
    inputs:
      packageType: 'sdk'
      version: '9.x'  # Or your target .NET version

  - script: |
      dotnet tool install -g uno.check
      uno-check --target linux --fix --non-interactive --ci
    displayName: 'Run uno-check'

  - script: dotnet build src/MyApp/MyApp.csproj -c Release -f net9.0-desktop -bl:$(Build.ArtifactStagingDirectory)/runtime-test-build.binlog
    displayName: 'Build Runtime Tests app'

  - task: PublishBuildArtifacts@1
    displayName: Publish Build Logs
    condition: always()
    inputs:
      PathtoPublish: $(build.artifactstagingdirectory)/runtime-test-build.binlog
      ArtifactName: runtime-test-build
      ArtifactType: Container

  - script: xvfb-run --auto-servernum --server-args='-screen 0 1280x1024x24' dotnet src/MyApp/bin/Release/net9.0-desktop/MyApp.dll
    displayName: 'Run Runtime Tests'
    env:
      UNO_RUNTIME_TESTS_RUN_TESTS: '{}'
      UNO_RUNTIME_TESTS_OUTPUT_PATH: '$(Common.TestResultsDirectory)/runtime-tests-results.xml'

  - task: PublishTestResults@2
    displayName: 'Publish Runtime Tests Results'
    condition: always()
    inputs:
      testRunTitle: 'Runtime Tests Run'
      testResultsFormat: 'NUnit'
      testResultsFiles: '$(Common.TestResultsDirectory)/runtime-tests-results.xml'
      failTaskOnFailedTests: true
```

Notes:
* This uses the Desktop (Skia) target with `net9.0-desktop` (or `net10.0-desktop` for .NET 10).
* The app runs headless using xvfb (virtual X server) on Linux.
* We use `{}` for the `UNO_RUNTIME_TESTS_RUN_TESTS` in order to run all tests with default configuration.
* If you want to test hot-reload scenarios (usually relevant only for library developers), you need to build your test project in debug (`-c Debug`).

### Running the tests via `dotnet test` (Microsoft.Testing.Platform)

As an alternative to the env-var flow above, the Desktop (Skia) head can opt in to [Microsoft.Testing.Platform](https://learn.microsoft.com/dotnet/core/testing/microsoft-testing-platform-intro) (MTP), so tests can be discovered and run via `dotnet test`, `dotnet run`, or an MTP-aware IDE Test Explorer, with per-test pass/fail results instead of a single aggregate NUnit-XML file. This is **opt-in and additive** — the env-var/NUnit-XML flow above (and the WASM runner below) keep working unchanged whether or not you enable this.

This is currently supported for the **Desktop head only** — mobile and WASM heads aren't naturally invoked through `dotnet test`'s process model.

**Setup** (in your Desktop head's `.csproj`, scoped to the desktop `TargetFramework`):

```xml
<PropertyGroup Condition="'$(TargetFramework)' == 'net10.0-desktop'">
	<IsTestingPlatformApplication>true</IsTestingPlatformApplication>
	<GenerateTestingPlatformEntryPoint>false</GenerateTestingPlatformEntryPoint>
	<DefineConstants>$(DefineConstants);HAS_UNO_RUNTIMETESTS_MTP</DefineConstants>
</PropertyGroup>
<ItemGroup Condition="'$(TargetFramework)' == 'net10.0-desktop'">
	<PackageReference Include="Microsoft.Testing.Platform" Version="2.3.1" />
	<PackageReference Include="Microsoft.Testing.Platform.MSBuild" Version="2.3.1" />
	<PackageReference Include="Microsoft.Testing.Extensions.TrxReport" Version="2.3.1" />
</ItemGroup>
```

And in your Desktop head's `Program.cs`, before the call that starts the native host loop (e.g. `host.Run()`):

```csharp
#if HAS_UNO_RUNTIMETESTS_MTP
if (args.Length > 0)
{
	_ = Uno.UI.RuntimeTests.Engine.MicrosoftTestingPlatformRunner.RunAsync(args);
}
#endif
```

`args.Length > 0` is the opt-in gate: a plain launch (double-click, `dotnet TestApp.dll` with no args, or the classic `UNO_RUNTIME_TESTS_*` env-var flow) always has zero CLI args, so it's unaffected. `dotnet test` (which passes `--server dotnettestcli ...`) and direct MTP CLI switches (`--list-tests`, `--filter-uid`, `--report-trx`, etc.) both have non-empty args, so they engage MTP.

Also add to your repo's `global.json` to use the newer, `dotnet test`-native MTP experience (requires the .NET 10 SDK):

```json
{
  "test": {
    "runner": "Microsoft.Testing.Platform"
  }
}
```

**Usage:**

```bash
# Run all tests
dotnet test --project src/MyApp/MyApp.csproj -f net10.0-desktop

# With a trx report
dotnet test --project src/MyApp/MyApp.csproj -f net10.0-desktop --report-trx
```

**Known limitations:**
* Test selection (`--filter-uid` / IDE "run selected tests") operates at the *method* level, matching the engine's existing filter/[sharding](#test-sharding) granularity — selecting one `[DataRow]` case runs all rows for that method.
* The underlying filter engine (`UnitTestFilter`) matches by substring containment (to support hierarchical filters like `Namespace & ClassName`), so a method whose name is a prefix of a sibling method's name (e.g. `Is_Sane` vs. `Is_Sane_With_DynamicData`) will match both — a pre-existing property of the filter engine, not specific to MTP.
* Per-test results are reported once the full run completes, not streamed live as each test executes.

See [`specs/003-mtp-integration/spec.md`](specs/003-mtp-integration/spec.md) for the full design and known open items.

### Running the tests automatically during CI on WebAssembly

For WebAssembly targets, a dedicated .NET tool (`Uno.UI.RuntimeTests.Engine.Wasm.Runner`) is available that:
1. Serves the WASM app via an embedded HTTP server
2. Provides an endpoint to receive test results (since WASM apps cannot write files to disk)
3. Launches a headless Chromium browser to run the tests
4. Collects results and writes them to disk

#### Installation

Install the tool globally:
```bash
dotnet tool install -g Uno.UI.RuntimeTests.Engine.Wasm.Runner
```

Or as a local tool in your project:
```bash
dotnet new tool-manifest  # if you don't have one
dotnet tool install Uno.UI.RuntimeTests.Engine.Wasm.Runner
```

#### Prerequisites

A Chromium-based browser must be available. The tool will search for:
1. Browsers installed via Playwright (`npx playwright install chromium`)
2. System-installed browsers (Chrome, Chromium, Edge)

To install Chromium via Playwright (recommended for CI):
```bash
npx playwright install chromium
```

#### Usage

```bash
# Run tests
uno-runtimetests-wasm --app-path ./publish/wwwroot --output ./results.xml
```

#### GitHub Actions Example

```yaml
jobs:
  wasm-runtime-tests:
    runs-on: ubuntu-latest

    steps:
    - uses: actions/checkout@v4

    - name: Setup .NET
      uses: actions/setup-dotnet@v4
      with:
        dotnet-version: '10.0.x'

    - name: Run uno-check
      run: |
        dotnet tool install -g uno.check
        uno-check --target wasm --fix --non-interactive --ci

    - name: Install WASM Runner tool
      run: dotnet tool install -g Uno.UI.RuntimeTests.Engine.Wasm.Runner

    - name: Install Chromium browser
      run: npx playwright install chromium

    - name: Build WASM app
      run: dotnet publish src/MyApp/MyApp.csproj -c Release -f net10.0-browserwasm -p:PublishTrimmed=false

    - name: Run WASM Runtime Tests
      run: |
        mkdir -p test-results
        uno-runtimetests-wasm \
          --app-path ./src/MyApp/bin/Release/net10.0-browserwasm/publish/wwwroot \
          --output ./test-results/wasm-runtime-tests.xml \
          --timeout 600

    - name: Publish Test Results
      uses: dorny/test-reporter@v1
      if: always()
      with:
        name: WASM Runtime Tests
        path: test-results/wasm-runtime-tests.xml
        reporter: dotnet-nunit
        fail-on-error: true
```

#### Command-line Options

* `--app-path`: Path to the published WASM app directory (required)
* `--output`: Path where test results will be written (required)
* `--filter`: Test filter expression (optional)
* `--timeout`: Timeout in seconds for test execution (default: 300). Use `0` to disable the timeout: the runner then waits until results are received, the browser exits, or the run is canceled (e.g. Ctrl+C). In CI, consider keeping a job-level timeout (e.g. `timeout-minutes`) in case the app hangs. When the timeout elapses, the results of the completed tests are still written (see [Results of incomplete runs](#results-of-incomplete-runs)).
* `--port`: Port to serve the WASM app on (default: auto-assign)
* `--headless`: Run browser in headless mode (default: true)
* `--browser-path`: Path to the Chromium-based browser executable (default: auto-detected). It must be the browser itself, not a launcher that exits after starting it: the run fails if the browser process exits before posting results.
* `--shard-index`: 1-based shard index for parallel test execution (optional, see [Test Sharding](#test-sharding))
* `--total-shards`: Total number of shards (optional, must be provided with `--shard-index`)
* `--aot-profile-output`: Path where AOT profile data will be written (optional, requires app built with AOT profiling enabled)

**Important notes for WASM testing:**
* Trimming must be disabled (`-p:PublishTrimmed=false`) when building the WASM app for runtime tests. The test engine uses reflection to discover and run tests, which is incompatible with trimming.
* A Chromium-based browser (Chrome, Chromium, or Edge) must be installed. Use `npx playwright install chromium` to install one.

#### Results of incomplete runs

The app streams the test results to the runner while the tests run. If the run does not complete, the runner still writes the `--output` file, so that CI can publish it. The file contains the results received so far, followed by a failed test case that says why the run did not complete, and which test was running at that time:

| Test case | Reason |
|-----------|--------|
| `WasmRunner.Timeout` | The `--timeout` elapsed |
| `WasmRunner.BrowserExited` | The browser exited before posting the results |
| `WasmRunner.Canceled` | The run was canceled (Ctrl+C or SIGTERM) |

A test that completed just before the run stopped can be missing, if its result was still being sent. The runner still exits with code `1`. The file uses the NUnit format of the results of a complete run. If the app was built with an older version of the engine, which does not stream its results, the file only contains the failed test case.

#### AOT Profile Extraction

The WASM runner supports extracting AOT (Ahead-of-Time) profile data during test execution. This profile captures which methods are called during the test run, allowing you to optimize subsequent builds by AOT-compiling frequently-used methods while keeping rarely-used code interpreted.

**Prerequisites:**

Build your WASM app with AOT profiling enabled:
```xml
<PropertyGroup>
  <WasmShellGenerateAOTProfile>true</WasmShellGenerateAOTProfile>
</PropertyGroup>
```

**Usage:**

```bash
uno-runtimetests-wasm \
  --app-path ./publish/wwwroot \
  --output ./test-results.xml \
  --aot-profile-output ./aot.profile \
  --timeout 600
```

**Using the extracted profile:**

Add the profile to your production build to optimize AOT compilation:
```xml
<PropertyGroup>
  <WasmShellMonoRuntimeExecutionMode>InterpreterAndAOT</WasmShellMonoRuntimeExecutionMode>
</PropertyGroup>
```
Then include the profile file in your project:
```xml
<ItemGroup>
  <WasmShellEnableAotProfile Include="aot.profile" />
</ItemGroup>
```

or place the `aot.profile` file at the root of the `Platfoms/WebAssembly` folder in your project.

**GitHub Actions example with AOT profile extraction:**

```yaml
- name: Build WASM app with AOT profiling
  run: |
    dotnet publish src/MyApp/MyApp.csproj \
      -c Release \
      -f net10.0-browserwasm \
      -p:PublishTrimmed=false \
      -p:WasmShellGenerateAOTProfile=true

- name: Run tests and extract AOT profile
  run: |
    mkdir -p test-results
    uno-runtimetests-wasm \
      --app-path ./src/MyApp/bin/Release/net10.0-browserwasm/publish/wwwroot \
      --output ./test-results/wasm-runtime-tests.xml \
      --aot-profile-output ./test-results/aot.profile \
      --timeout 600

- name: Upload AOT Profile
  uses: actions/upload-artifact@v4
  with:
    name: aot-profile
    path: test-results/aot.profile
```

**Notes:**
* Profile extraction has a 30-second timeout independent of the test execution timeout.
* If AOT profiling is not enabled in the build, a warning will be logged but tests will complete successfully.
* The profile file will only be created if profile data is available.

### Test Sharding

Test sharding splits your test suite across multiple parallel CI jobs, reducing wall-clock time proportionally. The engine assigns each **individual test method** to a shard using a deterministic hash, so the same test always runs on the same shard regardless of discovery order.

#### How it works

Each test method's fully-qualified name (e.g., `MyNamespace.MyClass.MyMethod`) is hashed with SHA1 and assigned to a shard via `hash % totalShards`. This provides:
- **Deterministic assignment**: the same test always lands on the same shard
- **Uniform distribution**: shards get roughly equal numbers of tests
- **Method-level granularity**: different methods in the same test class can run on different shards

Data-driven tests (`[DataRow]`) keep all rows on the same shard as their parent method.

#### Desktop (environment variables)

Set `UNO_RUNTIME_TESTS_SHARD_INDEX` (1-based) and `UNO_RUNTIME_TESTS_TOTAL_SHARDS`:

```bash
UNO_RUNTIME_TESTS_SHARD_INDEX=1 UNO_RUNTIME_TESTS_TOTAL_SHARDS=4 \
  UNO_RUNTIME_TESTS_RUN_TESTS='{}' \
  UNO_RUNTIME_TESTS_OUTPUT_PATH=results-shard1.xml \
  dotnet MyApp.dll
```

#### WASM Runner (CLI)

```bash
uno-runtimetests-wasm \
  --app-path ./publish/wwwroot \
  --output ./results-shard1.xml \
  --shard-index 1 --total-shards 4
```

#### Azure Pipelines auto-detection

When using `strategy: parallel: N` in Azure Pipelines, the engine automatically detects `System.JobPositionInPhase` and `System.TotalJobsInPhase` as a fallback, so you don't need to pass shard arguments explicitly:

```yaml
jobs:
- job: Runtime_Tests
  strategy:
    parallel: 4

  steps:
  - script: dotnet build src/MyApp/MyApp.csproj -c Release -f net10.0-desktop
    displayName: 'Build'

  - script: |
      xvfb-run --auto-servernum --server-args='-screen 0 1280x1024x24' \
        dotnet src/MyApp/bin/Release/net10.0-desktop/MyApp.dll
    displayName: 'Run Runtime Tests (shard $(System.JobPositionInPhase)/$(System.TotalJobsInPhase))'
    env:
      UNO_RUNTIME_TESTS_RUN_TESTS: '{}'
      UNO_RUNTIME_TESTS_OUTPUT_PATH: '$(Common.TestResultsDirectory)/runtime-tests-results.xml'

  - task: PublishTestResults@2
    condition: always()
    inputs:
      testRunTitle: 'Runtime Tests (shard $(System.JobPositionInPhase))'
      testResultsFormat: 'NUnit'
      testResultsFiles: '$(Common.TestResultsDirectory)/runtime-tests-results.xml'
      failTaskOnFailedTests: true
```

#### GitHub Actions (WASM with matrix)

```yaml
jobs:
  wasm-runtime-tests:
    runs-on: ubuntu-latest
    strategy:
      matrix:
        shard: [1, 2, 3, 4]

    steps:
    - uses: actions/checkout@v4

    - name: Setup .NET
      uses: actions/setup-dotnet@v4
      with:
        dotnet-version: '10.0.x'

    - name: Install tools
      run: |
        dotnet tool install -g Uno.UI.RuntimeTests.Engine.Wasm.Runner
        npx playwright install chromium

    - name: Build WASM app
      run: dotnet publish src/MyApp/MyApp.csproj -c Release -f net10.0-browserwasm -p:PublishTrimmed=false

    - name: Run WASM Runtime Tests (shard ${{ matrix.shard }}/4)
      run: |
        mkdir -p test-results
        uno-runtimetests-wasm \
          --app-path ./src/MyApp/bin/Release/net10.0-browserwasm/publish/wwwroot \
          --output ./test-results/wasm-runtime-tests.xml \
          --shard-index ${{ matrix.shard }} --total-shards 4 \
          --timeout 600

    - name: Publish Test Results
      uses: dorny/test-reporter@v1
      if: always()
      with:
        name: 'WASM Runtime Tests (shard ${{ matrix.shard }})'
        path: test-results/wasm-runtime-tests.xml
        reporter: dotnet-nunit
        fail-on-error: true
```

#### JSON config

Sharding can also be configured via the JSON config passed in `UNO_RUNTIME_TESTS_RUN_TESTS`:

```bash
UNO_RUNTIME_TESTS_RUN_TESTS='{"ShardIndex":0,"TotalShards":4}' \
  UNO_RUNTIME_TESTS_OUTPUT_PATH=results.xml dotnet MyApp.dll
```

Note: when using JSON config, `ShardIndex` is **0-based** (0 to N-1). The environment variables and CLI use **1-based** indexing (1 to N) and convert automatically.

#### Edge cases

* **Empty shard**: If a shard has no tests assigned (e.g., more shards than tests), it exits successfully with code 0.
* **Single shard** (`--total-shards 1`): All tests run — sharding is effectively disabled.
* **Combined with filters**: Filters are applied first, then sharding selects from the filtered set.

### Running the tests automatically during CI on mobile targets
Alternatively, you can also run the runtime-tests on the CI using ["UI Tests"](https://github.com/unoplatform/Uno.UITest). Here is an example of how it's integrated in uno's core CI](https://github.com/unoplatform/uno/blob/master/src/SamplesApp/SamplesApp.UITests/RuntimeTests.cs#L32.
