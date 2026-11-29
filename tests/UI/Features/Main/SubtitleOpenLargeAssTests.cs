using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using Nikse.SubtitleEdit;
using Nikse.SubtitleEdit.Core.Common;
using Nikse.SubtitleEdit.Core.SubtitleFormats;
using Nikse.SubtitleEdit.Features.Main;
using Nikse.SubtitleEdit.Features.Shared;
using Nikse.SubtitleEdit.Logic.Config;
using System.Text;

namespace UITests.Features.Main;

public class SubtitleOpenLargeAssTests : IDisposable
{
    private const long LargeFileSize = 120_000_000;
    private readonly string _testRoot = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "SubtitleEdit.LargeFileTests"));
    private readonly string _tempDirectory;
    private readonly List<Window> _windows = new();
    private readonly SettingsScope _settings = new("File.OpenLastFileOnStart");

    public SubtitleOpenLargeAssTests()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Se.Settings.File.OpenLastFileOnStart = false;
        _tempDirectory = Path.Combine(_testRoot, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDirectory);
    }

    public void Dispose()
    {
        foreach (var window in _windows)
        {
            foreach (var owned in window.OwnedWindows.ToArray())
            {
                owned.Close();
            }

            window.Close();
        }

        _settings.Dispose();

        var target = Path.GetFullPath(_tempDirectory);
        if (target.StartsWith(_testRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) && Directory.Exists(target))
        {
            Directory.Delete(target, recursive: true);
        }
    }

    private (Window Window, MainViewModel Vm) ShowMainWindow()
    {
        var services = new ServiceCollection();
        services.AddSubtitleEditServices();
        Locator.Services = services.BuildServiceProvider();
        var window = new Window { Width = 1400, Height = 900 };
        _windows.Add(window);
        MainView.NextHostWindow = window;
        var view = new MainView();
        window.Content = view;
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        // The headless test output has no mpv binary. Decline only that first-run download
        // prompt; the file-open assertions below must still see any import error dialog.
        foreach (var prompt in window.OwnedWindows.OfType<MessageBox>().Where(box =>
                     box.Title == string.Format(Se.Language.General.DownloadXQuestion, "mpv")).ToArray())
        {
            prompt.Close(MessageBoxResult.No);
        }
        Dispatcher.UIThread.RunJobs();
        var vm = (MainViewModel)view.DataContext!;
        window.SuppressSaveChangesPromptOnClose(vm);
        return (window, vm);
    }

    [AvaloniaTheory]
    [InlineData(false, ".ASS")]
    [InlineData(true, ".ssa")]
    public async Task ScriptLargerThan100Mb_OpensWithItsCuesAndTags_WithoutRewritingTheFile(bool ssa, string extension)
    {
        SubtitleFormat format = ssa ? new SubStationAlpha() : new AdvancedSubStationAlpha();
        const string firstText = "{\\pos(320,240)}Large script";
        var subtitle = new Subtitle();
        subtitle.Paragraphs.Add(new Paragraph(firstText, 1000, 2000));
        subtitle.Paragraphs.Add(new Paragraph("Second line", 3000, 4000));
        var script = ssa ? format.ToText(subtitle, "Large script test") : """
            [Script Info]
            ScriptType: v4.00+
            PlayResX: 640
            PlayResY: 480

            [V4+ Styles]
            Format: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding
            Style: Default,Arial,20,&H00FFFFFF,&H000000FF,&H00000000,&H00000000,0,0,0,0,100,100,0,0,1,1,0,2,10,10,10,1

            [Events]
            Format: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text
            Dialogue: 0,0:00:01.00,0:00:02.00,Default,,0,0,0,,{\pos(320,240)}Large script
            Dialogue: 0,0:00:03.00,0:00:04.00,Default,,0,0,0,,Second line
            """;
        var fileName = Path.Combine(_tempDirectory, "large-script" + extension);
        using (var stream = File.Create(fileName))
        {
            using (var writer = new StreamWriter(stream, new UTF8Encoding(true), 4096, leaveOpen: true))
            {
                writer.WriteLine(script);
            }

            // Blank padding after the events exercises the real byte-size gate without
            // manufacturing hundreds of thousands of cues or changing the subtitle's content.
            var padding = Encoding.ASCII.GetBytes(new string(' ', 65534) + "\r\n");
            while (stream.Position + padding.Length <= LargeFileSize)
            {
                stream.Write(padding);
            }

            var remaining = (int)(LargeFileSize - stream.Position);
            if (remaining > 0)
            {
                stream.Write(padding.AsSpan(0, remaining - 1));
                stream.WriteByte((byte)'\n');
            }
        }

        Assert.Equal(LargeFileSize, new FileInfo(fileName).Length);
        var (window, vm) = ShowMainWindow();
        var opening = vm.SubtitleOpen(fileName, skipLoadVideo: true);
        Dispatcher.UIThread.RunJobs();
        var dialogs = window.OwnedWindows.OfType<MessageBox>().ToList();
        Assert.True(dialogs.Count == 0, string.Join(" | ", dialogs.Select(dialog =>
            string.Join(" / ", dialog.GetVisualDescendants().OfType<TextBlock>().Select(text => text.Text)))));
        await opening.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(2, vm.Subtitles.Count);
        Assert.Equal(format.Name, vm.SelectedSubtitleFormat.Name);
        Assert.Equal(firstText, vm.Subtitles[0].Text);
        Assert.Equal(TimeSpan.FromSeconds(1), vm.Subtitles[0].StartTime);
        Assert.Equal("Second line", vm.Subtitles[1].Text);
        Assert.False(vm.HasChanges());
        Assert.Equal(LargeFileSize, new FileInfo(fileName).Length);
    }

    [AvaloniaFact]
    public async Task UnrecognizedLargeFile_StillShowsTheSizeError()
    {
        var fileName = Path.Combine(_tempDirectory, "large-unknown.txt");
        using (var stream = File.Create(fileName))
        {
            stream.SetLength(LargeFileSize);
        }

        var (window, vm) = ShowMainWindow();
        var opening = vm.SubtitleOpen(fileName, skipLoadVideo: true);
        Dispatcher.UIThread.RunJobs();
        var messageBox = Assert.Single(window.OwnedWindows.OfType<MessageBox>());
        Assert.Contains(messageBox.GetVisualDescendants().OfType<TextBlock>(),
            text => text.Text == Se.Language.Main.ErrorLoadLargeFile);
        messageBox.Close();
        await opening.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Empty(vm.Subtitles);
    }
}
