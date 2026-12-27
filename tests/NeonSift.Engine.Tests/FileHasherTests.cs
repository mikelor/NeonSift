using System.IO.Hashing;
using NeonSift.Engine.Ingestion;
using NeonSift.Engine.Tests.Support;

namespace NeonSift.Engine.Tests;

public sealed class FileHasherTests : IDisposable
{
    private readonly TempFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(XxHash128FileHasher.BufferSize)]
    [InlineData((XxHash128FileHasher.BufferSize * 2) + 17)]
    public async Task The_streamed_hash_equals_the_hash_of_the_whole_content(int size)
    {
        var path = _folder.WriteFile("photo.jpg", seed: size, size);

        var hash = await new XxHash128FileHasher().HashAsync(path, TestContext.Current.CancellationToken);

        Assert.Equal(16, hash.Length);
        Assert.Equal(XxHash128.Hash(File.ReadAllBytes(path)), hash);
    }

    [Fact]
    public async Task A_file_another_program_has_open_for_writing_can_still_be_hashed()
    {
        var path = _folder.WriteFile("photo.jpg", seed: 7, size: 64);

        await using var editor = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.Read);

        var hash = await new XxHash128FileHasher().HashAsync(path, TestContext.Current.CancellationToken);
        Assert.Equal(16, hash.Length);
    }
}
