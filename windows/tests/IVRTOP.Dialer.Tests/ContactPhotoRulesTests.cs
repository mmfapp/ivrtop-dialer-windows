using IVRTOP.Dialer.Core.Infrastructure;
using Xunit;

namespace IVRTOP.Dialer.Tests;

public class ContactPhotoRulesTests
{
    [Theory]
    [InlineData(4000u, 3000u, 341u, 256u)]
    [InlineData(3000u, 4000u, 256u, 341u)]
    [InlineData(1000u, 1000u, 256u, 256u)]
    [InlineData(100u, 50u, 512u, 256u)]      // small pictures are scaled up
    public void Scales_the_shorter_side_to_256(uint w, uint h, uint ew, uint eh) =>
        Assert.Equal((ew, eh), ContactPhotoRules.ScaledSize(w, h));

    [Theory]
    [InlineData(4000u, 3000u, true)]
    [InlineData(800u, 100u, true)]          // 8:1
    [InlineData(801u, 100u, false)]         // a strip
    [InlineData(10000u, 1u, false)]
    [InlineData(10001u, 10000u, false)]     // over 100 MP
    [InlineData(0u, 10u, false)]
    public void Refuses_strips_and_huge_images(uint w, uint h, bool ok) => Assert.Equal(ok, ContactPhotoRules.IsAcceptable(w, h));

    [Fact]
    public void Empty_image_is_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => ContactPhotoRules.ScaledSize(0, 10));
        Assert.Throws<ArgumentOutOfRangeException>(() => ContactPhotoRules.CenterSquare(10, 0));
    }

    [Theory]
    [InlineData(341, 256, 42, 0, 256)]
    [InlineData(256, 341, 0, 42, 256)]
    [InlineData(256, 256, 0, 0, 256)]
    public void Crops_the_centred_square(int w, int h, int x, int y, int side) =>
        Assert.Equal((x, y, side), ContactPhotoRules.CenterSquare(w, h));

    [Fact]
    public void Only_files_it_stored_are_trusted()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ivr-photos");
        var name = ContactPhotoRules.NewFileName();
        Assert.Matches("^[0-9a-f]{32}\\.png$", name);
        Assert.True(ContactPhotoRules.IsStoredPhoto(Path.Combine(dir, name), dir));
        Assert.True(ContactPhotoRules.IsStoredPhoto(Path.Combine(dir, name), dir + Path.DirectorySeparatorChar));
        Assert.False(ContactPhotoRules.IsStoredPhoto(Path.Combine(dir, "..", name), dir));                 // outside
        Assert.False(ContactPhotoRules.IsStoredPhoto(Path.Combine(dir, "sub", name), dir));                // sub folder
        Assert.False(ContactPhotoRules.IsStoredPhoto(Path.Combine(dir, "photo.png"), dir));                // other name
        Assert.False(ContactPhotoRules.IsStoredPhoto(Path.Combine(dir, name[..^4] + ".exe"), dir));
        Assert.False(ContactPhotoRules.IsStoredPhoto(@"C:\Windows\System32\" + name, dir));
        Assert.False(ContactPhotoRules.IsStoredPhoto(@"\\server\share\" + name, dir));
        Assert.False(ContactPhotoRules.IsStoredPhoto("", dir));
        Assert.False(ContactPhotoRules.IsStoredPhoto(null, dir));
        Assert.False(ContactPhotoRules.IsStoredPhoto("a\0b", dir));
    }
}
