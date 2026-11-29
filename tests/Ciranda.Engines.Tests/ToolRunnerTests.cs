using Ciranda.Core.Catalog;
using Ciranda.Core.Jobs;
using Ciranda.Core.Tools;
using Ciranda.Engines.Images;
using Ciranda.Fixtures;
using ImageMagick;

namespace Ciranda.Engines.Tests;

/// <summary>Every tool runner: one happy path and one edge case.</summary>
public class ToolRunnerTests
{
    private static string Copy(string fixture, TempDir dir, string name)
    {
        string target = dir.Combine(name);
        File.Copy(fixture.Contains('.') ? SampleFiles.Variant(fixture)! : SampleFiles.For(fixture)!, target);
        return target;
    }

    private static Task<Job> Run(string tool, object? options, params string[] inputs) =>
        Engines.RunAsync(new JobRequest(inputs, new ToolOperation(tool, options)));

    private static MagickImage Open(string path)
    {
        using var stream = File.OpenRead(path);
        return new MagickImage(stream);
    }

    private static Task<Media.MediaInfo> Probe(string path) => Engines.Set.Ffmpeg.ProbeAsync(path, CancellationToken.None);

    // ================================================================ images
    [Fact]
    public async Task Image_compress_preset_makes_a_smaller_file()
    {
        using var _ = new CultureScope("pt-BR");
        using var dir = new TempDir();
        string big = dir.Combine("foto.jpg");
        using (var noisy = new MagickImage("plasma:", 2400, 1600))
        {
            noisy.Quality = 98;
            ImageIO.Write(noisy, big, MagickFormat.Jpeg);
        }

        var job = await Run(FormatCatalog.ToolIds.Compress, new CompressImageOptions(CompressMode.Preset, CompressPreset.Small), big);

        job.State.Should().Be(JobState.Succeeded, job.Error?.Details);
        job.Result!.Outputs.Should().Equal(dir.Combine("foto (comprimida).jpg"));
        new FileInfo(job.Result.Outputs[0]).Length.Should().BeLessThan(new FileInfo(big).Length / 2);
        using var result = Open(job.Result.Outputs[0]);
        Math.Max(result.Width, result.Height).Should().Be(1920u, "the Small preset caps the long side at 1920 px");
    }

    [Fact]
    public async Task Image_compress_hits_a_size_goal_by_searching_the_quality()
    {
        using var dir = new TempDir();
        string big = dir.Combine("foto.webp");
        using (var noisy = new MagickImage("plasma:", 1600, 1200))
        {
            ImageIO.Write(noisy, big, MagickFormat.WebP);
        }

        var job = await Run(FormatCatalog.ToolIds.Compress, new CompressImageOptions(CompressMode.TargetSize, TargetBytes: 60 * 1024), big);

        job.State.Should().Be(JobState.Succeeded, job.Error?.Details);
        new FileInfo(job.Result!.Outputs[0]).Length.Should().BeLessThanOrEqualTo(60 * 1024);
    }

    [Fact]
    public async Task Image_compress_to_an_impossible_size_explains_the_minimum()
    {
        using var _ = new CultureScope("pt-BR");
        using var dir = new TempDir();
        string big = dir.Combine("foto.jpg");
        using (var noisy = new MagickImage("plasma:", 2000, 2000))
        {
            ImageIO.Write(noisy, big, MagickFormat.Jpeg);
        }

        var job = await Run(FormatCatalog.ToolIds.Compress, new CompressImageOptions(CompressMode.TargetSize, TargetBytes: 1024), big);

        job.State.Should().Be(JobState.Failed);
        job.Error!.UserMessage.Should().StartWith("Não é possível atingir esse tamanho").And.Contain("KB");
        Directory.GetFiles(dir.Path).Should().ContainSingle();
    }

    [Fact]
    public async Task Metadata_strip_removes_exif_and_gps()
    {
        using var _ = new CultureScope("pt-BR");
        using var dir = new TempDir();
        string photo = Copy("photo-gps.jpg", dir, "praia.jpg");
        using (var before = Open(photo))
        {
            before.GetExifProfile()!.GetValue(ExifTag.GPSLatitude).Should().NotBeNull("the fixture has GPS");
        }

        var job = await Run(FormatCatalog.ToolIds.Metadata, MetadataOptions.Strip, photo);

        job.State.Should().Be(JobState.Succeeded, job.Error?.Details);
        job.Result!.Outputs.Should().Equal(dir.Combine("praia (sem metadados).jpg"));
        using var after = Open(job.Result.Outputs[0]);
        after.GetExifProfile().Should().BeNull("EXIF, GPS and camera data are gone");
    }

    [Fact]
    public async Task Metadata_edit_sets_camera_date_and_location_and_can_clear_gps()
    {
        using var dir = new TempDir();
        string photo = Copy("photo-gps.jpg", dir, "praia.jpg");
        var fields = new Dictionary<string, string?>
        {
            [MetadataKeys.CameraMake] = "Ciranda Cam",
            [MetadataKeys.Author] = "Teste",
            [MetadataKeys.DateTaken] = "2020-01-02 03:04:05",
            [MetadataKeys.Latitude] = "-8.0476",
            [MetadataKeys.Longitude] = "-34.8770",
        };

        var job = await Run(FormatCatalog.ToolIds.Metadata, new MetadataOptions(false, fields), photo);

        job.State.Should().Be(JobState.Succeeded, job.Error?.Details);
        using (var edited = Open(job.Result!.Outputs[0]))
        {
            var exif = edited.GetExifProfile()!;
            exif.GetValue(ExifTag.Make)!.Value.Should().Be("Ciranda Cam");
            exif.GetValue(ExifTag.DateTimeOriginal)!.Value.Should().Be("2020:01:02 03:04:05");
            exif.GetValue(ExifTag.GPSLatitudeRef)!.Value.Should().Be("S");
            exif.GetValue(ExifTag.GPSLongitudeRef)!.Value.Should().Be("W");
        }

        var cleared = await Run(FormatCatalog.ToolIds.Metadata,
            new MetadataOptions(false, new Dictionary<string, string?> { [MetadataKeys.Latitude] = "", [MetadataKeys.Longitude] = "" }), photo);
        using var noGps = Open(cleared.Result!.Outputs[0]);
        noGps.GetExifProfile()!.GetValue(ExifTag.GPSLatitude).Should().BeNull();
    }

    [Fact]
    public async Task Edit_brightens_with_exposure_and_identity_keeps_the_picture()
    {
        using var dir = new TempDir();
        string photo = Copy("jpg", dir, "foto.jpg");

        var bright = await Run(FormatCatalog.ToolIds.Edit, new EditImageOptions(Exposure: 40), photo);
        var styled = await Run(FormatCatalog.ToolIds.Edit, new EditImageOptions(Contrast: 20, Saturation: 30, Temperature: 25, Sharpness: 40, Vignette: 30, Filter: ImageFilter.Vivid), photo);
        styled.State.Should().Be(JobState.Succeeded, styled.Error?.Details);
        var same = await Run(FormatCatalog.ToolIds.Edit, new EditImageOptions(), photo);

        bright.State.Should().Be(JobState.Succeeded, bright.Error?.Details);
        same.State.Should().Be(JobState.Succeeded, same.Error?.Details);
        using var original = Open(photo);
        using var brighter = Open(bright.Result!.Outputs[0]);
        using var identical = Open(same.Result!.Outputs[0]);
        brighter.Statistics().GetChannel(PixelChannel.Red)!.Mean.Should().BeGreaterThan(original.Statistics().GetChannel(PixelChannel.Red)!.Mean);
        identical.Compare(original, ErrorMetric.RootMeanSquared).Should().BeLessThan(0.03);
    }

    [Fact]
    public async Task Annotate_draws_and_an_empty_list_is_a_plain_copy()
    {
        using var dir = new TempDir();
        string photo = Copy("png", dir, "tela.png");
        var items = new[]
        {
            new Annotation(AnnotationKind.Arrow, 20, 20, 200, 150, "#FF0000", 8),
            new Annotation(AnnotationKind.Rectangle, 40, 40, 120, 100),
            new Annotation(AnnotationKind.Number, 250, 60, 0, 0, Number: 3),
            new Annotation(AnnotationKind.Text, 30, 220, 0, 0, Text: "Olá"),
        };

        var drawn = await Run(FormatCatalog.ToolIds.Annotate, new AnnotateOptions(items), photo);
        var empty = await Run(FormatCatalog.ToolIds.Annotate, new AnnotateOptions([]), photo);

        drawn.State.Should().Be(JobState.Succeeded, drawn.Error?.Details);
        using var original = Open(photo);
        using var annotated = Open(drawn.Result!.Outputs[0]);
        using var copy = Open(empty.Result!.Outputs[0]);
        annotated.Compare(original, ErrorMetric.RootMeanSquared).Should().BeGreaterThan(0.01);
        copy.Compare(original, ErrorMetric.RootMeanSquared).Should().BeLessThan(0.001);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(9, 16)]
    public async Task Background_builds_a_canvas_with_the_chosen_aspect(int aw, int ah)
    {
        using var dir = new TempDir();
        string photo = Copy("jpg", dir, "foto.jpg");

        var job = await Run(FormatCatalog.ToolIds.Background, new BackgroundOptions(AspectWidth: aw, AspectHeight: ah, PaddingPercent: 10), photo);

        job.State.Should().Be(JobState.Succeeded, job.Error?.Details);
        using var result = Open(job.Result!.Outputs[0]);
        ((double)result.Width / result.Height).Should().BeApproximately((double)aw / ah, 0.01);
        result.Width.Should().BeGreaterThanOrEqualTo((uint)SampleFiles.Width);
    }

    [Fact]
    public async Task Crop_keeps_the_rectangle_and_clamps_out_of_bounds_boxes()
    {
        using var dir = new TempDir();
        string photo = Copy("png", dir, "foto.png");

        var exact = await Run(FormatCatalog.ToolIds.Crop, new CropOptions(CropMode.Rectangle, new PixelBox(10, 20, 100, 80)), photo);
        var clamped = await Run(FormatCatalog.ToolIds.Crop, new CropOptions(CropMode.Rectangle, new PixelBox(300, 200, 500, 500)), photo);
        var square = await Run(FormatCatalog.ToolIds.Crop, new CropOptions(CropMode.Exact, ExactWidth: 64, ExactHeight: 64), photo);

        using (var a = Open(exact.Result!.Outputs[0]))
        {
            (a.Width, a.Height).Should().Be((100u, 80u));
        }

        using (var b = Open(clamped.Result!.Outputs[0]))
        {
            (b.Width, b.Height).Should().Be((20u, 40u), "the box is clamped to the 320×240 image");
        }

        using var c = Open(square.Result!.Outputs[0]);
        (c.Width, c.Height).Should().Be((64u, 64u));
    }

    [Fact]
    public async Task Redact_covers_with_solid_colour_or_irreversible_blur()
    {
        using var dir = new TempDir();
        string photo = Copy("jpg", dir, "foto.jpg");
        var box = new PixelBox(100, 60, 120, 90);

        var solid = await Run(FormatCatalog.ToolIds.Redact, new RedactOptions([new RedactRegion(box)], RedactStyle.Solid, "#000000"), photo);
        var blur = await Run(FormatCatalog.ToolIds.Redact, new RedactOptions([new RedactRegion(box)], RedactStyle.Blur), photo);

        using (var s = Open(solid.Result!.Outputs[0]))
        {
            var pixel = s.GetPixels().GetPixel(160, 100).ToColor()!;
            (pixel.R + pixel.G + pixel.B).Should().BeLessThan(3000, "the area is black");
        }

        using var original = Open(photo);
        using var blurred = Open(blur.Result!.Outputs[0]);
        using var a = (MagickImage)original.CloneArea(new MagickGeometry(100, 60, 120, 90));
        using var b = (MagickImage)blurred.CloneArea(new MagickGeometry(100, 60, 120, 90));
        a.Compare(b, ErrorMetric.RootMeanSquared).Should().BeGreaterThan(0.05, "the region is unrecognisable");
    }

    [Theory]
    [InlineData(CollageLayout.Grid)]
    [InlineData(CollageLayout.Row)]
    [InlineData(CollageLayout.Column)]
    [InlineData(CollageLayout.Featured)]
    public async Task Collage_lays_out_every_photo(CollageLayout layout)
    {
        using var dir = new TempDir();
        string[] photos = [Copy("jpg", dir, "1.jpg"), Copy("png", dir, "2.png"), Copy("webp", dir, "3.webp")];

        var job = await Run(FormatCatalog.ToolIds.Collage, new CollageOptions(photos, layout, Width: 1200), photos);

        job.State.Should().Be(JobState.Succeeded, job.Error?.Details);
        using var result = Open(job.Result!.Outputs[0]);
        result.Width.Should().Be(1200u);
        result.Height.Should().BeGreaterThan(100u);
    }

    // ================================================================ video
    [Fact]
    public async Task Video_compress_preset_keeps_the_original_and_writes_mp4()
    {
        using var _ = new CultureScope("pt-BR");
        using var dir = new TempDir();
        string video = Copy("mkv", dir, "filme.mkv");

        var job = await Run(FormatCatalog.ToolIds.Compress, new CompressVideoOptions(CompressMode.Preset, CompressPreset.Small), video);

        job.State.Should().Be(JobState.Succeeded, job.Error?.Details);
        job.Result!.Outputs.Should().Equal(dir.Combine("filme (comprimido).mp4"));
        File.Exists(video).Should().BeTrue();
        (await Probe(job.Result.Outputs[0])).Duration.Should().BeApproximately(SampleFiles.DurationSeconds, 0.2);
    }

    [Fact]
    public async Task Video_compress_two_pass_to_a_size_and_refuses_impossible_sizes()
    {
        using var _ = new CultureScope("pt-BR");
        using var dir = new TempDir();
        string video = Copy("mp4", dir, "clipe.mp4");

        var sized = await Run(FormatCatalog.ToolIds.Compress, new CompressVideoOptions(CompressMode.TargetSize, TargetBytes: 200 * 1024), video);
        var impossible = await Run(FormatCatalog.ToolIds.Compress, new CompressVideoOptions(CompressMode.TargetSize, TargetBytes: 2 * 1024), video);

        sized.State.Should().Be(JobState.Succeeded, sized.Error?.Details);
        new FileInfo(sized.Result!.Outputs[0]).Length.Should().BeLessThan(260 * 1024);
        impossible.State.Should().Be(JobState.Failed);
        impossible.Error!.UserMessage.Should().StartWith("Não é possível atingir esse tamanho");
    }

    [Fact]
    public async Task Video_metadata_sets_and_strips_tags()
    {
        using var dir = new TempDir();
        string video = Copy("mp4", dir, "clipe.mp4");

        var tagged = await Run(FormatCatalog.ToolIds.Metadata, new MetadataOptions(false, new Dictionary<string, string?> { [MetadataKeys.Title] = "Ciranda ao vivo" }), video);
        tagged.State.Should().Be(JobState.Succeeded, tagged.Error?.Details);
        var stripped = await Run(FormatCatalog.ToolIds.Metadata, MetadataOptions.Strip, tagged.Result!.Outputs[0]);
        stripped.State.Should().Be(JobState.Succeeded, stripped.Error?.Details);

        (await Tags(tagged.Result.Outputs[0])).Should().Contain("Ciranda ao vivo");
        (await Tags(stripped.Result!.Outputs[0])).Should().NotContain("Ciranda ao vivo");
    }

    private static async Task<string> Tags(string path)
    {
        var result = await Processes.ProcessRunner.RunAsync(Engines.Locator.FfprobePath!, ["-v", "error", "-show_entries", "format_tags", "-of", "json", path],
            new Processes.ProcessRunOptions(), CancellationToken.None);
        return result.Stdout;
    }

    [Fact]
    public async Task Trim_cuts_precisely_and_rejects_an_empty_range()
    {
        using var _ = new CultureScope("pt-BR");
        using var dir = new TempDir();
        string video = Copy("mp4", dir, "video.mp4");

        var trimmed = await Run(FormatCatalog.ToolIds.Trim, new TrimOptions(TimeSpan.FromSeconds(0.5), TimeSpan.FromSeconds(1.5)), video);
        var empty = await Run(FormatCatalog.ToolIds.Trim, new TrimOptions(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1)), video);

        trimmed.State.Should().Be(JobState.Succeeded, trimmed.Error?.Details);
        trimmed.Result!.Outputs.Should().Equal(dir.Combine("video (aparado).mp4"));
        (await Probe(trimmed.Result.Outputs[0])).Duration.Should().BeApproximately(1.0, 0.1);
        empty.State.Should().Be(JobState.Failed);
        empty.Error!.UserMessage.Should().Contain("intervalo escolhido está vazio");
    }

    [Fact]
    public async Task Audio_trim_can_remove_silence_at_both_ends()
    {
        using var dir = new TempDir();
        string audio = Copy("padded.wav", dir, "fala.wav");

        var job = await Run(FormatCatalog.ToolIds.Trim, new TrimOptions(TimeSpan.Zero, TimeSpan.FromSeconds(3), RemoveEdgeSilence: true), audio);

        job.State.Should().Be(JobState.Succeeded, job.Error?.Details);
        (await Probe(job.Result!.Outputs[0])).Duration.Should().BeApproximately(1.0, 0.15, "only the tone in the middle remains");
    }

    [Fact]
    public async Task Video_crop_changes_the_frame_and_keeps_audio()
    {
        using var dir = new TempDir();
        string video = Copy("mp4", dir, "video.mp4");

        var job = await Run(FormatCatalog.ToolIds.Crop, new CropOptions(CropMode.Rectangle, new PixelBox(40, 20, 160, 120)), video);
        var square = await Run(FormatCatalog.ToolIds.Crop, new CropOptions(CropMode.Aspect, AspectWidth: 1, AspectHeight: 1), video);

        job.State.Should().Be(JobState.Succeeded, job.Error?.Details);
        var info = await Probe(job.Result!.Outputs[0]);
        info.DisplaySize.Should().Be((160, 120));
        info.Audio.Should().NotBeNull();
        (await Probe(square.Result!.Outputs[0])).DisplaySize.Should().Be((240, 240));
    }

    [Theory]
    [InlineData(2.0, 1.0)]
    [InlineData(0.5, 4.0)]
    [InlineData(4.0, 0.5)]
    public async Task Speed_changes_duration_and_keeps_audio(double factor, double expected)
    {
        using var dir = new TempDir();
        string video = Copy("mp4", dir, "video.mp4");

        var job = await Run(FormatCatalog.ToolIds.Speed, new SpeedOptions(factor), video);

        job.State.Should().Be(JobState.Succeeded, job.Error?.Details);
        var info = await Probe(job.Result!.Outputs[0]);
        info.Duration.Should().BeApproximately(expected, 0.2);
        info.Audio.Should().NotBeNull();
    }

    [Fact]
    public void Atempo_chains_factors_outside_its_range()
    {
        Tools.MediaToolRunner.Atempo(4).Should().Be("atempo=2.0,atempo=2");
        Tools.MediaToolRunner.Atempo(0.25).Should().Be("atempo=0.5,atempo=0.5");
        Tools.MediaToolRunner.Atempo(1.5).Should().Be("atempo=1.5");
    }

    [Fact]
    public async Task Frame_exports_full_resolution_png_and_several_frames_to_a_folder()
    {
        using var _ = new CultureScope("pt-BR");
        using var dir = new TempDir();
        string video = Copy("mp4", dir, "video.mp4");

        var one = await Run(FormatCatalog.ToolIds.Frame, new FrameOptions([TimeSpan.FromSeconds(1)]), video);
        var many = await Run(FormatCatalog.ToolIds.Frame, new FrameOptions([TimeSpan.FromSeconds(0.2), TimeSpan.FromSeconds(1.2), TimeSpan.FromSeconds(1.8)]), video);

        one.State.Should().Be(JobState.Succeeded, one.Error?.Details);
        using (var frame = Open(one.Result!.Outputs[0]))
        {
            (frame.Width, frame.Height).Should().Be(((uint)SampleFiles.Width, (uint)SampleFiles.Height));
        }

        Directory.GetFiles(many.Result!.Outputs[0], "*.png").Should().HaveCount(3);
        many.Result.Outputs[0].Should().EndWith("video (quadros)");
    }

    [Fact]
    public async Task Split_writes_each_part_to_a_new_folder_and_rejects_cuts_outside_the_video()
    {
        using var _ = new CultureScope("pt-BR");
        using var dir = new TempDir();
        string video = Copy("mp4", dir, "video.mp4");

        var job = await Run(FormatCatalog.ToolIds.Split, new SplitOptions([TimeSpan.FromSeconds(1)]), video);
        var outside = await Run(FormatCatalog.ToolIds.Split, new SplitOptions([TimeSpan.FromSeconds(30)]), video);

        job.State.Should().Be(JobState.Succeeded, job.Error?.Details);
        var parts = Directory.GetFiles(job.Result!.Outputs[0]).OrderBy(f => f).ToList();
        parts.Select(Path.GetFileName).Should().Equal("video (parte 1).mp4", "video (parte 2).mp4");
        foreach (var part in parts)
        {
            (await Probe(part)).Duration.Should().BeApproximately(1.0, 0.15);
        }

        outside.State.Should().Be(JobState.Failed);
    }

    [Theory]
    [InlineData(RedactStyle.Solid)]
    [InlineData(RedactStyle.Blur)]
    public async Task Video_redact_hides_a_region_for_a_time_range(RedactStyle style)
    {
        using var dir = new TempDir();
        string video = Copy("mp4", dir, "video.mp4");
        var region = new RedactRegion(new PixelBox(100, 80, 120, 80), TimeSpan.FromSeconds(0.5), TimeSpan.FromSeconds(1.5));

        var job = await Run(FormatCatalog.ToolIds.Redact, new RedactOptions([region], style), video);

        job.State.Should().Be(JobState.Succeeded, job.Error?.Details);
        if (style == RedactStyle.Solid)
        {
            string frame = dir.Combine("f.png");
            await ((Tools.MediaToolRunner)Engines.Tools.Single(t => t is Tools.MediaToolRunner)).ExtractFrameAsync(job.Result!.Outputs[0], TimeSpan.FromSeconds(1), frame, CancellationToken.None);
            using var image = Open(frame);
            var pixel = image.GetPixels().GetPixel(160, 120).ToColor()!;
            (pixel.R + pixel.G + pixel.B).Should().BeLessThan(6000);
        }
    }

    [Fact]
    public async Task Join_concats_compatible_clips_without_reencoding_and_normalises_mixed_ones()
    {
        using var _ = new CultureScope("pt-BR");
        using var dir = new TempDir();
        string a = Copy("mp4", dir, "a.mp4");
        string b = Copy("mp4", dir, "b.mp4");
        string c = Copy("mkv", dir, "c.mkv");
        string small = dir.Combine("d.mp4");
        var crop = await Run(FormatCatalog.ToolIds.Crop, new CropOptions(CropMode.Rectangle, new PixelBox(0, 0, 160, 120)), c);
        File.Move(crop.Result!.Outputs[0], small);

        var same = await Run(FormatCatalog.ToolIds.JoinVideos, new OrderOptions([b, a]), a, b);
        var mixed = await Run(FormatCatalog.ToolIds.JoinVideos, new OrderOptions([a, small]), a, small);

        same.State.Should().Be(JobState.Succeeded, same.Error?.Details);
        same.Result!.Outputs.Should().Equal(dir.Combine("b (e mais 1) (juntos).mp4"));
        (await Probe(same.Result.Outputs[0])).Duration.Should().BeApproximately(4.0, 0.25);
        mixed.State.Should().Be(JobState.Succeeded, mixed.Error?.Details);
        var info = await Probe(mixed.Result!.Outputs[0]);
        info.Duration.Should().BeApproximately(4.0, 0.3);
        info.DisplaySize.Should().Be((320, 240), "everything is normalised to the first clip");
    }

    // ================================================================ audio
    [Fact]
    public async Task Audio_compress_lowers_the_bitrate_and_turns_lossless_into_aac()
    {
        using var _ = new CultureScope("pt-BR");
        using var dir = new TempDir();
        string wav = Copy("wav", dir, "voz.wav");
        string mp3 = Copy("mp3", dir, "musica.mp3");

        var fromWav = await Run(FormatCatalog.ToolIds.Compress, new CompressAudioOptions(64), wav);
        var fromMp3 = await Run(FormatCatalog.ToolIds.Compress, new CompressAudioOptions(48, Mono: true), mp3);

        fromWav.Result!.Outputs.Should().Equal(dir.Combine("voz (comprimido).m4a"));
        new FileInfo(fromWav.Result.Outputs[0]).Length.Should().BeLessThan(new FileInfo(wav).Length / 4);
        var info = await Probe(fromMp3.Result!.Outputs[0]);
        info.Audio!.Channels.Should().Be(1);
        new FileInfo(fromMp3.Result.Outputs[0]).Length.Should().BeLessThan(new FileInfo(mp3).Length);
    }

    [Fact]
    public async Task Audio_metadata_sets_title_and_artist_then_strips_them()
    {
        using var dir = new TempDir();
        string mp3 = Copy("mp3", dir, "musica.mp3");
        var fields = new Dictionary<string, string?> { [MetadataKeys.Title] = "Cirandeiro", [MetadataKeys.Artist] = "Lia", [MetadataKeys.Album] = "Itamaracá" };

        var tagged = await Run(FormatCatalog.ToolIds.Metadata, new MetadataOptions(false, fields), mp3);
        var stripped = await Run(FormatCatalog.ToolIds.Metadata, MetadataOptions.Strip, tagged.Result!.Outputs[0]);

        string tags = await Tags(tagged.Result.Outputs[0]);
        tags.Should().Contain("Cirandeiro").And.Contain("Lia").And.Contain("Itamaracá");
        (await Tags(stripped.Result!.Outputs[0])).Should().NotContain("Cirandeiro");
    }

    [Fact]
    public async Task Normalize_reaches_the_target_loudness()
    {
        using var dir = new TempDir();
        string audio = Copy("wav", dir, "voz.wav");

        var job = await Run(FormatCatalog.ToolIds.Normalize, new NormalizeOptions(-16), audio);

        job.State.Should().Be(JobState.Succeeded, job.Error?.Details);
        var measure = await Processes.ProcessRunner.RunAsync(Engines.Locator.FfmpegPath!,
            ["-hide_banner", "-i", job.Result!.Outputs[0], "-af", "ebur128", "-f", "null", "NUL"], new Processes.ProcessRunOptions(), CancellationToken.None);
        // Per-frame lines also print "I: … LUFS"; the integrated value is in the final summary.
        var match = System.Text.RegularExpressions.Regex.Match(measure.StderrTail, @"Integrated loudness:\s+I:\s+(-?\d+(\.\d+)?) LUFS");
        match.Success.Should().BeTrue(measure.StderrTail);
        double.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture).Should().BeApproximately(-16, 1.5);
    }

    [Theory]
    [InlineData(VisualizeLayout.Landscape, 1920, 1080)]
    [InlineData(VisualizeLayout.Portrait, 1080, 1920)]
    public async Task Visualize_makes_a_waveform_video(VisualizeLayout layout, int width, int height)
    {
        using var dir = new TempDir();
        string audio = Copy("mp3", dir, "musica.mp3");

        var job = await Run(FormatCatalog.ToolIds.Visualize, new VisualizeOptions(layout, "#FF5E5B"), audio);

        job.State.Should().Be(JobState.Succeeded, job.Error?.Details);
        var info = await Probe(job.Result!.Outputs[0]);
        info.DisplaySize.Should().Be((width, height));
        info.Audio.Should().NotBeNull();
        info.Duration.Should().BeApproximately(SampleFiles.DurationSeconds, 0.25);
    }

    [Fact]
    public async Task Beep_replaces_ranges_and_rejects_empty_ranges()
    {
        using var dir = new TempDir();
        string audio = Copy("wav", dir, "fala.wav");

        var job = await Run(FormatCatalog.ToolIds.Beep, new BeepOptions([new TimeRange(TimeSpan.FromSeconds(0.5), TimeSpan.FromSeconds(1))]), audio);
        var empty = await Run(FormatCatalog.ToolIds.Beep, new BeepOptions([new TimeRange(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1))]), audio);

        job.State.Should().Be(JobState.Succeeded, job.Error?.Details);
        (await Probe(job.Result!.Outputs[0])).Duration.Should().BeApproximately(SampleFiles.DurationSeconds, 0.1);
        empty.State.Should().Be(JobState.Failed);
    }

    // ================================================================ pdf
    [Fact]
    public async Task Pdf_compress_resamples_big_images_and_notes_already_optimised_files()
    {
        using var _ = new CultureScope("pt-BR");
        using var dir = new TempDir();
        string photo = dir.Combine("grande.png");
        using (var noisy = new MagickImage("plasma:", 3000, 2200))
        {
            ImageIO.Write(noisy, photo, MagickFormat.Png);
        }

        string heavy = dir.Combine("pesado.pdf");
        ImagePdf.Write([photo], heavy, new Core.Settings.QualitySettings { JpegQuality = 98 }, _ => { }, CancellationToken.None);
        string text = Copy("pdf", dir, "texto.pdf");

        var compressed = await Run(FormatCatalog.ToolIds.Compress, new CompressPdfOptions(CompressPreset.Small), heavy);
        var already = await Run(FormatCatalog.ToolIds.Compress, new CompressPdfOptions(CompressPreset.High), text);

        compressed.State.Should().Be(JobState.Succeeded, compressed.Error?.Details);
        new FileInfo(compressed.Result!.Outputs[0]).Length.Should().BeLessThan(new FileInfo(heavy).Length / 3);
        using (var pdf = UglyToad.PdfPig.PdfDocument.Open(compressed.Result.Outputs[0]))
        {
            pdf.NumberOfPages.Should().Be(1);
        }

        already.State.Should().Be(JobState.Succeeded, already.Error?.Details);
        using var check = UglyToad.PdfPig.PdfDocument.Open(already.Result!.Outputs[0]);
        string.Join(' ', check.GetPages().Select(p => p.Text)).Should().Contain("irandinha");
    }

    [Fact]
    public async Task Pdf_metadata_sets_fields_and_strips_them()
    {
        using var dir = new TempDir();
        string pdf = Copy("pdf", dir, "doc.pdf");
        var fields = new Dictionary<string, string?> { [MetadataKeys.Title] = "Título novo", [MetadataKeys.Author] = "Autora" };

        var set = await Run(FormatCatalog.ToolIds.Metadata, new MetadataOptions(false, fields), pdf);
        var strip = await Run(FormatCatalog.ToolIds.Metadata, MetadataOptions.Strip, set.Result!.Outputs[0]);

        using (var a = UglyToad.PdfPig.PdfDocument.Open(set.Result.Outputs[0]))
        {
            a.Information.Title.Should().Be("Título novo");
            a.Information.Author.Should().Be("Autora");
        }

        using var b = UglyToad.PdfPig.PdfDocument.Open(strip.Result!.Outputs[0]);
        b.Information.Title.Should().BeNullOrEmpty();
        b.Information.Author.Should().BeNullOrEmpty();
    }

    [Fact]
    public async Task Organize_reorders_rotates_duplicates_and_rejects_an_empty_result()
    {
        using var _ = new CultureScope("pt-BR");
        using var dir = new TempDir();
        string pdf = Copy("pdf", dir, "doc.pdf");
        var pages = new[] { new OrganizedPage(1, 90), new OrganizedPage(0, 0), new OrganizedPage(0, 180) };

        var job = await Run(FormatCatalog.ToolIds.Organize, new OrganizePdfOptions(pages), pdf);
        var empty = await Run(FormatCatalog.ToolIds.Organize, new OrganizePdfOptions([]), pdf);

        job.State.Should().Be(JobState.Succeeded, job.Error?.Details);
        job.Result!.Outputs.Should().Equal(dir.Combine("doc (organizado).pdf"));
        using var result = UglyToad.PdfPig.PdfDocument.Open(job.Result.Outputs[0]);
        result.NumberOfPages.Should().Be(3);
        result.GetPage(1).Text.Should().Contain("Segunda");
        result.GetPage(1).Rotation.Value.Should().Be(90);
        result.GetPage(3).Rotation.Value.Should().Be(180);
        empty.State.Should().Be(JobState.Failed);
    }

    [Fact]
    public async Task Merge_follows_the_chosen_order()
    {
        using var _ = new CultureScope("pt-BR");
        using var dir = new TempDir();
        string first = Copy("pdf", dir, "um.pdf");
        string second = Copy("scanned.pdf", dir, "dois.pdf");

        var job = await Run(FormatCatalog.ToolIds.MergePdfs, new OrderOptions([second, first]), first, second);

        job.State.Should().Be(JobState.Succeeded, job.Error?.Details);
        job.Result!.Outputs.Should().Equal(dir.Combine("dois (e mais 1) (mesclado).pdf"));
        using var merged = UglyToad.PdfPig.PdfDocument.Open(job.Result.Outputs[0]);
        merged.NumberOfPages.Should().Be(3);
        merged.GetPage(2).Text.Should().Contain("Relatório");
    }
}
