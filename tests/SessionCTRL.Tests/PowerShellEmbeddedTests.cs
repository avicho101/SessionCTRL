using System.Buffers.Binary;
using System.Text;
using SessionCTRL.Infrastructure.PowerShell;

namespace SessionCTRL.Tests;

public class PtyFramesTests
{
    [Fact]
    public async Task FramesRoundTripInOrderAndEndCleanly()
    {
        using var ms = new MemoryStream();
        var input = Encoding.UTF8.GetBytes("Write-Output 'hi'\r");
        var resize = new byte[8];
        BinaryPrimitives.WriteInt32LittleEndian(resize.AsSpan(0, 4), 130);
        BinaryPrimitives.WriteInt32LittleEndian(resize.AsSpan(4, 4), 40);
        var output = new byte[70_000];
        new Random(7).NextBytes(output);
        PtyFrames.Write(ms, PtyFrames.Input, input);
        PtyFrames.Write(ms, PtyFrames.Resize, resize);
        PtyFrames.Write(ms, PtyFrames.Output, output);
        ms.Position = 0;

        var f1 = await PtyFrames.ReadAsync(ms, CancellationToken.None);
        Assert.NotNull(f1);
        Assert.Equal(PtyFrames.Input, f1!.Value.Type);
        Assert.Equal(input, f1.Value.Payload);

        var f2 = await PtyFrames.ReadAsync(ms, CancellationToken.None);
        Assert.NotNull(f2);
        Assert.Equal(PtyFrames.Resize, f2!.Value.Type);
        Assert.Equal(resize, f2.Value.Payload);

        var f3 = await PtyFrames.ReadAsync(ms, CancellationToken.None);
        Assert.NotNull(f3);
        Assert.Equal(PtyFrames.Output, f3!.Value.Type);
        Assert.Equal(output, f3.Value.Payload);

        Assert.Null(await PtyFrames.ReadAsync(ms, CancellationToken.None));
    }

    [Fact]
    public async Task FrameReaderRejectsTruncatedOrOversizedFrames()
    {
        using var truncated = new MemoryStream(new byte[] { PtyFrames.Input, 10, 0, 0, 0, 1, 2 });
        await Assert.ThrowsAsync<EndOfStreamException>(() => PtyFrames.ReadAsync(truncated, CancellationToken.None));

        using var huge = new MemoryStream();
        huge.WriteByte(PtyFrames.Output);
        huge.Write(new byte[] { 0xFF, 0xFF, 0xFF, 0x7F });
        huge.Position = 0;
        await Assert.ThrowsAsync<InvalidDataException>(() => PtyFrames.ReadAsync(huge, CancellationToken.None));
    }
}
