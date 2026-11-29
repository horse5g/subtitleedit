using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Nikse.SubtitleEdit.Controls.AudioVisualizerControl;
using Nikse.SubtitleEdit.Features.Main;
using Nikse.SubtitleEdit.Logic.Config;
using Nikse.SubtitleEdit.Logic.Media;
using SkiaSharp;

namespace UITests.Controls;

public class TimelineOverlapTests : IDisposable
{
    private readonly List<Window> _windows = new();
    private readonly List<TimelineTracks> _timelines = new();
    private readonly SettingsScope _settings = new("Waveform.SnapToFrames", "Waveform.SnapToShotChanges", "Waveform.AllowOverlap");

    public void Dispose()
    {
        foreach (var window in _windows)
        {
            window.Close();
        }

        foreach (var timeline in _timelines)
        {
            timeline.Dispose();
        }

        _settings.Dispose();
    }

    private static SubtitleLineViewModel Line(double start, double end, int layer = 0, string actor = "Rin", string style = "Dialogue") => new()
    {
        Text = $"{actor}: {start} - {end}",
        StartTime = TimeSpan.FromSeconds(start),
        EndTime = TimeSpan.FromSeconds(end),
        Layer = layer,
        Actor = actor,
        Style = style,
    };

    private (Window Window, AudioVisualizer Source, TimelineTracks Tracks) Open(
        List<SubtitleLineViewModel> lines, TimelineTrackGrouping grouping = TimelineTrackGrouping.None)
    {
        Se.Settings.Waveform.SnapToFrames = false;
        Se.Settings.Waveform.SnapToShotChanges = false;
        var source = new AudioVisualizer
        {
            WavePeaks = new WavePeakData2(100, new WavePeak2[100 * 300]),
            ZoomFactor = 1,
            Height = 100,
        };
        source.SetPosition(0, lines, 0, -1, new List<SubtitleLineViewModel>());
        var tracks = new TimelineTracks
        {
            Source = source,
            GetAllParagraphs = () => lines,
            TextLabel = "Text",
            LayerLabel = "Layer",
            OriginalLabel = "Original",
            ShowVideoRow = false,
            Grouping = grouping,
        };
        var panel = new StackPanel { Children = { tracks, source } };
        var window = new Window { Width = 1000, Height = 600, Content = panel };
        _windows.Add(window);
        _timelines.Add(tracks);
        window.Show();
        Settle(window);
        return (window, source, tracks);
    }

    private static void Settle(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    private static double RowY(TimelineTracks tracks, int row) =>
        tracks.SubtitleRowsTop + row * ((tracks.TrackCount > 2 ? TimelineTracks.CompactSubtitleRowHeight : TimelineTracks.SubtitleRowHeight) + TimelineTracks.RowGap) + 12;

    private static Point WindowPoint(Window window, TimelineTracks tracks, double x, int row) =>
        tracks.TranslatePoint(new Point(x, RowY(tracks, row)), window)!.Value;

    [AvaloniaTheory]
    [InlineData(TimelineTrackGrouping.None)]
    [InlineData(TimelineTrackGrouping.Layer)]
    [InlineData(TimelineTrackGrouping.Actor)]
    [InlineData(TimelineTrackGrouping.Style)]
    public void OverlapsWithinOneGroup_GetSeparateRows_AndBackToBackCuesReuseRows(TimelineTrackGrouping grouping)
    {
        var longLine = Line(1, 10);
        var innerLine = Line(2, 4);
        var nextInnerLine = Line(4, 6);
        var nextLine = Line(10, 12);
        var (_, _, tracks) = Open(new() { nextLine, innerLine, longLine, nextInnerLine }, grouping);

        Assert.Equal(2, tracks.TrackCount);
        Assert.NotEqual(tracks.GetParagraphTrackIndex(longLine), tracks.GetParagraphTrackIndex(innerLine));
        Assert.Equal(tracks.GetParagraphTrackIndex(innerLine), tracks.GetParagraphTrackIndex(nextInnerLine));
        Assert.Equal(tracks.GetParagraphTrackIndex(longLine), tracks.GetParagraphTrackIndex(nextLine));
        Assert.Same(longLine, tracks.HitTestParagraph(new Point(300, RowY(tracks, 0))));
        Assert.Same(innerLine, tracks.HitTestParagraph(new Point(300, RowY(tracks, 1))));
    }

    [AvaloniaFact]
    public void GroupsBeyondSix_StayDistinct_AndLayersSortNumerically()
    {
        var lines = Enumerable.Range(0, 12).Reverse().Select(layer => Line(1, 4, layer)).ToList();
        var (_, _, tracks) = Open(lines, TimelineTrackGrouping.Layer);

        Assert.Equal(12, tracks.TrackCount);
        foreach (var line in lines)
        {
            Assert.Equal(line.Layer, tracks.GetParagraphTrackIndex(line));
            Assert.Equal($"Layer {line.Layer}", tracks.GetTrackLabel(line.Layer));
            Assert.Same(line, tracks.HitTestParagraph(new Point(200, RowY(tracks, line.Layer))));
        }

        Assert.Equal(TimelineTracks.MaxViewportHeight, tracks.ViewportHeight);
    }

    [AvaloniaFact]
    public void EachGroupKeepsItsOwnOverlapRows()
    {
        var anna = Line(1, 5, actor: "Anna");
        var annaOverlap = Line(2, 4, actor: " anna ");
        var bob = Line(1, 5, actor: "Bob");
        var bobOverlap = Line(2, 4, actor: "Bob");
        var (_, _, tracks) = Open(new() { anna, annaOverlap, bob, bobOverlap }, TimelineTrackGrouping.Actor);

        Assert.Equal(4, tracks.TrackCount);
        Assert.Equal(0, tracks.GetParagraphTrackIndex(anna));
        Assert.Equal(1, tracks.GetParagraphTrackIndex(annaOverlap));
        Assert.Equal(2, tracks.GetParagraphTrackIndex(bob));
        Assert.Equal(3, tracks.GetParagraphTrackIndex(bobOverlap));
    }

    [AvaloniaFact]
    public void ScrollingAndZooming_DoNotReassignTracks()
    {
        var lines = new List<SubtitleLineViewModel> { Line(1, 6), Line(2, 4), Line(90, 110, actor: "Mina") };
        var (_, source, tracks) = Open(lines, TimelineTrackGrouping.Actor);
        var before = lines.Select(tracks.GetParagraphTrackIndex).ToArray();

        source.StartPositionSeconds = 90;
        source.ZoomFactor = 2;
        tracks.UpdateTracks();

        Assert.Equal(before, lines.Select(tracks.GetParagraphTrackIndex).ToArray());
    }

    [AvaloniaFact]
    public void ReplacingTheFileWithTheSameTrackCount_RefreshesTheAssignments()
    {
        var lines = new List<SubtitleLineViewModel> { Line(1, 5), Line(2, 4) };
        var (_, source, tracks) = Open(lines);
        var first = Line(1, 5);
        var second = Line(2, 4);
        lines.Clear();
        lines.AddRange(new[] { first, second });
        source.SetPosition(0, lines, 0, -1, new List<SubtitleLineViewModel>());
        tracks.UpdateTracks();

        Assert.Same(second, tracks.HitTestParagraph(new Point(300, RowY(tracks, 1))));
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void MovingOrTrimmingAnOverlappingCue_OnlyChangesThePointedAtRow(bool trim)
    {
        var first = Line(2, 4);
        var second = Line(2, 4);
        var (window, _, tracks) = Open(new() { first, second });
        var start = WindowPoint(window, tracks, trim ? 399 : 300, 1);
        var end = new Point(start.X + 100, start.Y);

        window.MouseMove(start);
        window.MouseDown(start, MouseButton.Left);
        window.MouseMove(end, RawInputModifiers.LeftMouseButton);
        window.MouseUp(end, MouseButton.Left);
        Settle(window);

        Assert.Equal(TimeSpan.FromSeconds(2), first.StartTime);
        Assert.Equal(TimeSpan.FromSeconds(4), first.EndTime);
        Assert.Equal(trim ? 2 : 3, second.StartTime.TotalSeconds, 1);
        Assert.Equal(5, second.EndTime.TotalSeconds, 1);
    }

    [AvaloniaFact]
    public void TrackAssignmentsStayFixedDuringADrag_ThenRepackOnRelease()
    {
        var first = Line(2, 4);
        var second = Line(2, 4);
        var (window, source, tracks) = Open(new() { first, second });
        var start = WindowPoint(window, tracks, 300, 1);
        var end = new Point(start.X + 300, start.Y);
        window.MouseMove(start);
        window.MouseDown(start, MouseButton.Left);
        window.MouseMove(end, RawInputModifiers.LeftMouseButton);
        Settle(window);

        Assert.True(source.IsPointerDragActive);
        tracks.UpdateTracks();
        Assert.Equal(2, tracks.TrackCount);
        Assert.Equal(1, tracks.GetParagraphTrackIndex(second));

        window.MouseUp(end, MouseButton.Left);
        tracks.UpdateTracks();
        Assert.False(source.IsPointerDragActive);
        Assert.Equal(1, tracks.TrackCount);
    }

    [AvaloniaFact]
    public void MultipleSelection_CanMoveCuesAcrossOverlapRowsTogether()
    {
        var first = Line(2, 4);
        var second = Line(2, 4);
        var (window, source, tracks) = Open(new() { first, second });
        source.AllSelectedParagraphs = new List<SubtitleLineViewModel> { first, second };
        var start = WindowPoint(window, tracks, 300, 1);
        var end = new Point(start.X + 100, start.Y);
        window.MouseMove(start);
        window.MouseDown(start, MouseButton.Left);
        window.MouseMove(end, RawInputModifiers.LeftMouseButton);
        window.MouseUp(end, MouseButton.Left);
        Settle(window);

        Assert.Equal(3, first.StartTime.TotalSeconds, 1);
        Assert.Equal(3, second.StartTime.TotalSeconds, 1);
    }

    [AvaloniaFact]
    public void DraggingIntoAnotherCue_WithOverlapEnabled_CreatesAnotherRowOnRelease()
    {
        var first = Line(2, 4);
        var second = Line(5, 7);
        var (window, _, tracks) = Open(new() { first, second });
        Se.Settings.Waveform.AllowOverlap = true;
        Assert.Equal(1, tracks.TrackCount);
        var start = WindowPoint(window, tracks, 300, 0);
        var end = new Point(start.X + 200, start.Y);
        window.MouseMove(start);
        window.MouseDown(start, MouseButton.Left);
        window.MouseMove(end, RawInputModifiers.LeftMouseButton);
        window.MouseUp(end, MouseButton.Left);
        tracks.UpdateTracks();

        Assert.Equal(4, first.StartTime.TotalSeconds, 1);
        Assert.Equal(6, first.EndTime.TotalSeconds, 1);
        Assert.Equal(2, tracks.TrackCount);
        Assert.NotEqual(tracks.GetParagraphTrackIndex(first), tracks.GetParagraphTrackIndex(second));
    }

    [AvaloniaFact]
    public void OriginalOverlaps_UseTheirOwnTimeCodes_AndOnlyDragTheChosenRow()
    {
        using var settings = new SettingsScope("General.LockOriginalToTranslation");
        Se.Settings.General.LockOriginalToTranslation = false;
        var first = Line(12, 14);
        var second = Line(16, 18);
        first.OriginalText = "First original";
        second.OriginalText = "Second original";
        first.SetOriginalTimeCodes(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4));
        second.SetOriginalTimeCodes(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4));
        var (window, _, tracks) = Open(new() { first, second });
        tracks.GetHasOriginal = () => true;
        tracks.GetCanEditOriginalTimeCodes = () => true;
        tracks.SetOriginalTimeCodes = (p, start, end) => p.SetOriginalTimeCodes(start, end);
        tracks.UpdateTracks();
        Settle(window);

        Assert.Equal(3, tracks.TrackCount);
        Assert.Same(first, tracks.HitTestParagraph(new Point(300, RowY(tracks, 1))));
        Assert.Same(second, tracks.HitTestParagraph(new Point(300, RowY(tracks, 2))));

        var start = WindowPoint(window, tracks, 300, 2);
        var end = new Point(start.X + 100, start.Y);
        window.MouseMove(start);
        window.MouseDown(start, MouseButton.Left);
        window.MouseMove(end, RawInputModifiers.LeftMouseButton);
        window.MouseUp(end, MouseButton.Left);
        Settle(window);

        Assert.Equal(TimeSpan.FromSeconds(2), first.EffectiveOriginalStartTime);
        Assert.Equal(3, second.EffectiveOriginalStartTime.TotalSeconds, 1);
        Assert.Equal(TimeSpan.FromSeconds(16), second.StartTime);
    }

    [AvaloniaFact]
    public void ReferenceOnlyRows_DoNotCreateWorkingSubtitleTracks()
    {
        var working = Line(2, 4, actor: "Anna");
        var reference = Line(2, 4, actor: "Reference");
        reference.IsReferenceOnly = true;
        var (_, _, tracks) = Open(new() { working, reference }, TimelineTrackGrouping.Actor);

        Assert.Equal(1, tracks.TrackCount);
        Assert.Equal("Anna", tracks.GetTrackLabel(0));
    }

    [AvaloniaFact]
    public void PointsBelowTheLastRow_DoNotSelectTheLastSubtitle()
    {
        var (_, _, tracks) = Open(new() { Line(2, 4) });
        Assert.Null(tracks.HitTestParagraph(new Point(300, tracks.Height + 10)));
    }

    [AvaloniaFact]
    public void OverlappingCues_AreActuallyDrawnOnBothRows()
    {
        var first = Line(1, 6);
        var second = Line(2, 4);
        first.Text = "First subtitle";
        second.Text = "Overlapping subtitle";
        var (window, source, tracks) = Open(new() { first, second }, TimelineTrackGrouping.Style);
        source.WaveformBackgroundColor = Colors.Black;
        source.ParagraphBackground = Colors.Lime;
        window.Height = tracks.Height + source.Height;
        Settle(window);
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();

        using var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        using var stream = new MemoryStream();
        frame.Save(stream, PngBitmapEncoderOptions.Default);
        using var bitmap = SKBitmap.Decode(stream.ToArray());
        Assert.True(bitmap.GetPixel(280, (int)RowY(tracks, 0)).Green > 100);
        Assert.True(bitmap.GetPixel(280, (int)RowY(tracks, 1)).Green > 100);
        File.WriteAllBytes(Path.Combine(AppContext.BaseDirectory, "TimelineOverlap.preview.png"), stream.ToArray());
    }
}
