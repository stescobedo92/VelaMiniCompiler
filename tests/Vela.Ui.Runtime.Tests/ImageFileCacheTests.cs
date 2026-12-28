using Xunit;

namespace Vela.Ui.Runtime.Tests;

public sealed class ImageFileCacheTests
{
    [Fact]
    public async Task LocalImagesAreInvalidatedAndEvictedByBytes()
    {
        var a = Path.GetTempFileName();
        var b = Path.GetTempFileName();
        try
        {
            var cache = new ImageFileCache(2, 3);
            await File.WriteAllBytesAsync(a, [1, 2]);
            await File.WriteAllBytesAsync(b, [3, 4]);
            var initial = await cache.ReadAsync(a);
            Assert.Same(initial, await cache.ReadAsync(a));
            _ = await cache.ReadAsync(b);
            Assert.NotSame(initial, await cache.ReadAsync(a));
            await File.WriteAllBytesAsync(a, [4]);
            Assert.Equal(new byte[] { 4 }, await cache.ReadAsync(a));
        }
        finally
        {
            File.Delete(a);
            File.Delete(b);
        }
    }
}
