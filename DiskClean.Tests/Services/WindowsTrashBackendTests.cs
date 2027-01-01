using DiskClean.Services;

namespace DiskClean.Tests.Services;

public sealed class WindowsTrashLocationResolverTests
{
    [Fact]
    public void Resolve_ReturnsOnlyCurrentSidPathForEachVolume()
    {
        const string sid = "S-1-5-21-10-20-30-1001";
        string[] volumes = [@"C:\", @"D:\"];

        var roots = WindowsTrashLocationResolver.Resolve(sid, volumes);

        Assert.Equal(
            volumes.Select(volume => Path.Combine(volume, "$Recycle.Bin", sid)),
            roots);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-a-sid")]
    [InlineData("S-1-5-21-10\\other")]
    [InlineData("S-1-5-21-10/other")]
    [InlineData("S-1-5-21-..")]
    public void Resolve_RejectsInvalidSid(string sid)
    {
        Assert.Throws<ArgumentException>(() =>
            WindowsTrashLocationResolver.Resolve(sid, [@"C:\"]));
    }
}
