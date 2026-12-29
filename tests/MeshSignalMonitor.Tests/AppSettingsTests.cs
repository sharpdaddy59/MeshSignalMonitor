namespace MeshSignalMonitor.Tests;

public class AppSettingsTests
{
    private static string NewFolder() => Directory.CreateTempSubdirectory("msm-test-").FullName;

    [Fact]
    public void ANewFolderAsksWhatClosingShouldDo()
    {
        var settings = new AppSettings(NewFolder());

        Assert.Equal(OnClose.Ask, settings.OnClose);
        Assert.Null(settings.Window);
    }

    [Fact]
    public void ChoicesSurviveARestart()
    {
        var folder = NewFolder();
        var settings = new AppSettings(folder);
        settings.OnClose = OnClose.KeepRecording;
        settings.Window = new WindowPlace(10, 20, 800, 600, true);

        var again = new AppSettings(folder);
        Assert.Equal(OnClose.KeepRecording, again.OnClose);
        Assert.Equal(new WindowPlace(10, 20, 800, 600, true), again.Window);
    }

    [Theory]
    [InlineData("not json at all")]
    [InlineData("""{ "OnClose": "Sometimes" }""")]
    [InlineData("""{ "OnClose": 7 }""")]
    [InlineData("null")]
    public void ADamagedFileIsTreatedAsNew(string content)
    {
        var folder = NewFolder();
        File.WriteAllText(Path.Combine(folder, "app.json"), content);

        var settings = new AppSettings(folder);
        Assert.Equal(OnClose.Ask, settings.OnClose);

        settings.OnClose = OnClose.Exit; // and can be written again
        Assert.Equal(OnClose.Exit, new AppSettings(folder).OnClose);
    }
}
