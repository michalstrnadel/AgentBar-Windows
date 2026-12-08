using System.Text;
using AgentBar.Core.Recap;
using Xunit;

namespace AgentBar.Core.Tests.Recap;

/// The GIF stitching behind `RecapEncoder` (WPF): WIC writes each frame as a GIF of its
/// own; these bytes turn them into one looping 89a file with a delay per frame.
public class WrapExportPlanGifTests
{
    // A 2 × 1 GIF as an encoder might write it: a global table of two colours, its own
    // control extension, then an image without a local table.
    private static readonly byte[] GlobalTableGif =
    {
        (byte)'G', (byte)'I', (byte)'F', (byte)'8', (byte)'9', (byte)'a',
        0x02, 0x00, 0x01, 0x00, 0x80, 0x00, 0x00,             // LSD: global table, 2 entries
        0xFF, 0x00, 0x00, 0x00, 0x00, 0xFF,                   // red, blue
        0x21, 0xF9, 0x04, 0x01, 0x00, 0x00, 0x00, 0x00,       // the encoder's control
        0x21, 0xFE, 0x02, (byte)'h', (byte)'i', 0x00,         // a comment
        0x2C, 0x00, 0x00, 0x00, 0x00, 0x02, 0x00, 0x01, 0x00, 0x00, // descriptor, no local table
        0x02, 0x02, 0x44, 0x01, 0x00,                         // LZW: min size, one sub-block, end
        0x3B,
    };

    private static readonly byte[] ImageData = { 0x02, 0x02, 0x44, 0x01, 0x00 };

    [Fact]
    public void GifHead_isA89aLogicalScreenThatLoopsForever()
    {
        var head = WrapExportPlan.GifHead(540, 960);
        Assert.Equal("GIF89a", Encoding.ASCII.GetString(head, 0, 6));
        Assert.Equal(540, head[6] | head[7] << 8);
        Assert.Equal(960, head[8] | head[9] << 8);
        Assert.Equal(0, head[10] & 0x80); // no global table: every frame brings its own
        Assert.Equal(new byte[] { 0x21, 0xFF, 0x0B }, head[13..16]);
        Assert.Equal("NETSCAPE2.0", Encoding.ASCII.GetString(head, 16, 11));
        Assert.Equal(new byte[] { 0x03, 0x01, 0x00, 0x00, 0x00 }, head[27..]);
    }

    [Fact]
    public void GifHead_refusesASizeAGifCannotSay()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => WrapExportPlan.GifHead(0, 10));
        Assert.Throws<ArgumentOutOfRangeException>(() => WrapExportPlan.GifHead(10, 70_000));
    }

    [Theory]
    [InlineData(0.07, 7)]
    [InlineData(0.066, 7)]
    [InlineData(3.4, 340)]
    [InlineData(0.001, 2)] // under 0.02 s browsers play at 0.1 s: never written
    public void GifFrameControl_carriesTheDelayInHundredths(double seconds, int hundredths)
    {
        var gce = WrapExportPlan.GifFrameControl(seconds);
        Assert.Equal(8, gce.Length);
        Assert.Equal(new byte[] { 0x21, 0xF9, 0x04 }, gce[..3]);
        Assert.Equal(0x04, gce[3]); // leave in place, no transparency
        Assert.Equal(hundredths, gce[4] | gce[5] << 8);
        Assert.Equal(0, gce[7]);
    }

    [Fact]
    public void HeldDelays_addUpToTheClip()
    {
        // 15 fps alternates 7s and 6s; ninety frames last six seconds, not 6.3.
        var total = 0;
        for (var n = 0; n < 90; n++)
        {
            var g = WrapExportPlan.GifFrameControl(WrapExportPlan.HeldDelay(n, n + 1, 15));
            total += g[4] | g[5] << 8;
        }
        Assert.Equal(600, total);
    }

    [Fact]
    public void GifImageBlock_movesTheGlobalTableIntoTheFrame()
    {
        var block = WrapExportPlan.GifImageBlock(GlobalTableGif);
        Assert.Equal(0x2C, block[0]);
        Assert.Equal(0x80, block[9]); // a local table of 2 entries now
        Assert.Equal(new byte[] { 0xFF, 0x00, 0x00, 0x00, 0x00, 0xFF }, block[10..16]);
        Assert.Equal(ImageData, block[16..]);
    }

    [Fact]
    public void GifImageBlock_keepsALocalTableAsItIs()
    {
        var gif = new List<byte>(GlobalTableGif[..13]); // LSD says global, but…
        gif[10] = 0x00;                                 // …no global table this time
        var image = new byte[] { 0x2C, 0, 0, 0, 0, 0x02, 0, 0x01, 0, 0x80, 1, 2, 3, 4, 5, 6 };
        gif.AddRange(image);
        gif.AddRange(ImageData);
        gif.Add(0x3B);
        var block = WrapExportPlan.GifImageBlock(gif.ToArray());
        Assert.Equal(image.Concat(ImageData).ToArray(), block);
    }

    [Fact]
    public void GifImageBlock_dropsTheEncodersExtensions()
    {
        var block = WrapExportPlan.GifImageBlock(GlobalTableGif);
        Assert.DoesNotContain((byte)0xF9, block[..10]);
        Assert.Equal(10 + 6 + ImageData.Length, block.Length);
    }

    [Fact]
    public void GifImageBlock_refusesWhatIsNotAGif()
    {
        Assert.Throws<InvalidDataException>(() => WrapExportPlan.GifImageBlock(Encoding.ASCII.GetBytes("\x89PNG\r\n\x1a\n.........")));
        Assert.Throws<InvalidDataException>(() => WrapExportPlan.GifImageBlock(GlobalTableGif[..30]));
    }

    [Fact]
    public void AStitchedFile_readsAsHeadFramesAndTrailer()
    {
        var file = new List<byte>(WrapExportPlan.GifHead(2, 1));
        for (var i = 0; i < 3; i++)
        {
            file.AddRange(WrapExportPlan.GifFrameControl(i == 2 ? 3.4 : 1 / 15.0));
            file.AddRange(WrapExportPlan.GifImageBlock(GlobalTableGif));
        }
        file.Add(WrapExportPlan.GifTrailer);
        var bytes = file.ToArray();
        Assert.Equal("GIF89a", Encoding.ASCII.GetString(bytes, 0, 6));
        Assert.Equal(0x3B, bytes[^1]);
        // Reading it back finds the first frame's image, with its table.
        Assert.Equal(WrapExportPlan.GifImageBlock(GlobalTableGif), WrapExportPlan.GifImageBlock(bytes));
    }
}
