namespace Uno.UI.RuntimeTests.Engine.Wasm.Runner;

internal sealed class BrowserProfile : IAsyncDisposable
{
	public string Path { get; } = Directory.CreateTempSubdirectory("uno-wasm-runner-").FullName;

	public async ValueTask DisposeAsync()
	{
		// Chromium children can briefly hold files open after the parent exits.
		// Cleanup must also work when the run's cancellation token has expired.
		for (var attempt = 0; ; attempt++)
		{
			try
			{
				Directory.Delete(Path, recursive: true);
				return;
			}
			catch (DirectoryNotFoundException)
			{
				return;
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
			{
				if (attempt == 4)
				{
					Log.Warning($"Could not delete browser profile '{Path}': {ex.Message}");
					return;
				}

				await Task.Delay(100 << attempt);
			}
		}
	}
}
