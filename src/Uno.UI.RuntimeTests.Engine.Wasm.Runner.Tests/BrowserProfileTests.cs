using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Uno.UI.RuntimeTests.Engine.Wasm.Runner.Tests;

[TestClass]
public class BrowserProfileTests
{
	[TestMethod]
	public async Task Dispose_RemovesNestedFilesAndPreservesOtherProfiles()
	{
		await using var other = new BrowserProfile();
		var profile = new BrowserProfile();
		await using (profile)
		{
			var cache = Directory.CreateDirectory(Path.Combine(profile.Path, "Default", "Cache"));
			await File.WriteAllTextAsync(Path.Combine(cache.FullName, "data"), "test");
		}

		Assert.IsFalse(Directory.Exists(profile.Path));
		Assert.IsTrue(Directory.Exists(other.Path));
	}

	[TestMethod]
	public async Task Dispose_AlreadyRemovedProfileIsHarmless()
	{
		await using var profile = new BrowserProfile();
		Directory.Delete(profile.Path);
	}

	[TestMethod]
	public async Task Dispose_RetriesAfterFileIsReleased()
	{
		var profile = new BrowserProfile();
		Task cleanup;
		using (File.Create(Path.Combine(profile.Path, "lock")))
		{
			cleanup = profile.DisposeAsync().AsTask();
		}

		await cleanup;
		Assert.IsFalse(Directory.Exists(profile.Path));
	}
}
