using System.Security.Cryptography;
using System.Text;

namespace MeshSignalMonitor.Tests;

public class SendingTests
{
    private static readonly DateTimeOffset Stamp = new(2026, 12, 28, 14, 0, 0, TimeSpan.Zero);

    private static SentMessage Sent(string text) => new(Stamp.AddMilliseconds(250), "A", new GroupText("Public", Stamp, "Me", text), 2);

    /// <summary>The message as it comes back from the mesh, repeated along the given path of 2-byte IDs.</summary>
    private static byte[] Repeat(string text, string path)
    {
        var body = Encoding.UTF8.GetBytes(text);
        var plain = new byte[(5 + body.Length + 15) / 16 * 16];
        BitConverter.TryWriteBytes(plain, (uint)Stamp.ToUnixTimeSeconds());
        body.CopyTo(plain, 5);
        using var aes = Aes.Create();
        aes.Key = Channel.Public.Key;
        var cipher = aes.EncryptEcb(plain, PaddingMode.None);
        var mac = HMACSHA256.HashData((byte[])[.. Channel.Public.Key, .. new byte[16]], cipher)[..2];
        return [0x15, (byte)(0x40 | path.Length / 4), .. Convert.FromHexString(path), Channel.Public.Hash, .. mac, .. cipher];
    }

    private static string NewFolder() => Directory.CreateTempSubdirectory("msm-test-").FullName;

    [Fact]
    public void FrameMatchesTheFirmware() =>
        Assert.Equal("030002" + "00000100" + "4869", Convert.ToHexString(BleRadio.ChannelTextFrame(2, DateTimeOffset.FromUnixTimeSeconds(65536), "Hi")));

    [Fact]
    public void ReadsTheRadiosNameAndIdSize()
    {
        Assert.Equal("Me 🐯", BleRadio.ReadSender([5, .. new byte[57], .. Encoding.UTF8.GetBytes("Me 🐯")]));
        Assert.Null(BleRadio.ReadSender([5, 1, 2]));

        var info = new byte[82];
        (info[0], info[1], info[81]) = (13, 10, 1);
        Assert.Equal(2, BleRadio.ReadIdBytes(info));
        info[1] = 9; // firmware that doesn't report it yet
        Assert.Null(BleRadio.ReadIdBytes(info));
    }

    [Fact]
    public void LengthIsCountedInBytesIncludingTheSender()
    {
        var link = new RadioLink("Me", 2, (_, _, _) => Task.CompletedTask);
        Assert.Equal(156, link.BytesLeft(""));
        Assert.Equal(152, link.BytesLeft(" 🐯\n"));
        Assert.Equal("a b", RadioLink.Tidy(" a\nb\t"));
    }

    [Fact]
    public void RepeatsAreMatchedToTheSentMessageAlsoAfterARestart()
    {
        var folder = NewFolder();
        using (var recorder = new Recorder(folder, "A"))
        {
            recorder.RecordSent(Sent("one: two"));
            recorder.Record(Stamp.AddSeconds(2), 5, -90, Repeat("Me: one: two", "b6c7"));
            recorder.Record(Stamp.AddSeconds(3), 5, -90, Repeat("Me: one: two", "b6c7d8e9"));
            recorder.Record(Stamp.AddSeconds(4), 5, -90, Repeat("Me: one: two", "e501a1b2"));
            recorder.Record(Stamp.AddSeconds(5), 5, -90, Repeat("Someone: else", "a1b2"));
            Check(recorder.Snapshot());
        }
        using var reopened = new Recorder(folder, "A");
        Check(reopened.Snapshot());

        static void Check(Snapshot data)
        {
            var all = Exchange.All(data);
            Assert.Equal(2, all.Count);
            Assert.Equal(2, all[0].Sent!.IdBytes);
            Assert.Equal(3, all[0].Copies.Count);
            Assert.Equal(["b6c7", "e501"], all[0].FirstRouters);
            Assert.Null(all[1].Sent);
        }
    }

    [Fact]
    public void MessageNobodyRepeatedIsStillShown()
    {
        using var recorder = new Recorder(NewFolder(), "A");
        recorder.RecordSent(Sent("hello"));
        var only = Assert.Single(Exchange.All(recorder.Snapshot()));
        Assert.Empty(only.Copies);
        Assert.Empty(only.FirstRouters);
    }

    [Fact]
    public void AnotherRadioHearingItDirectlyIsNotARouterPickingItUp()
    {
        using var a = new Recorder(NewFolder(), "A");
        using var b = new Recorder(NewFolder(), "B");
        a.RecordSent(Sent("hello"));
        b.Record(Stamp.AddSeconds(1), 12, -30, Repeat("Me: hello", ""));
        var only = Assert.Single(Exchange.All(Merge.Combine([a.Snapshot(), b.Snapshot()])));
        Assert.NotNull(only.Sent);
        Assert.Single(only.Copies);
        Assert.Empty(only.FirstRouters);
    }

    [Fact]
    public void OnlyChannelsOnTheRadioCanBeSentTo()
    {
        using var recorder = new Recorder(NewFolder(), "A");
        Assert.Empty(recorder.Sendable()); // Public can always be read, but the radio may not have it
        recorder.SetChannel(0, "public", Channel.Public.Key);
        recorder.SetChannel(3, "#test", new byte[16]);
        Assert.Equal(["Public", "#test"], recorder.Sendable());
        Assert.Equal((byte?)3, recorder.SlotOf("#test"));
        Assert.Equal((byte?)0, recorder.SlotOf("Public"));
        Assert.Null(recorder.SlotOf("#other"));
    }
}
