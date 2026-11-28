using System.Globalization;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Presentation;
using A = DocumentFormat.OpenXml.Drawing;

namespace Ciranda.Engines.Documents;

/// <summary>One slide for a PDF page: the rendered page fills the slide and its text lines sit on top as text boxes.</summary>
public sealed record SlidePage(byte[] Jpeg, double PageWidth, double PageHeight, IReadOnlyList<PageLine> Lines);

/// <summary>
/// Minimal but complete PresentationML package (master, layout, theme) built with the Open XML SDK. Text boxes
/// are placed exactly over the rendered text and filled with fully transparent ink, so the slide looks like the
/// PDF page while the text stays selectable, searchable and editable (recolour it to show the edit).
/// </summary>
public static class PptxWriter
{
    private const long SlideWidth = 12192000; // 13.333 in
    private const long EmuPerPoint = 12700;

    public static void Write(Stream output, IReadOnlyList<SlidePage> pages, string title)
    {
        double aspect = pages.Count > 0 ? pages[0].PageHeight / pages[0].PageWidth : 0.5625;
        long slideHeight = Math.Clamp((long)(SlideWidth * aspect), 914400, 51206400);
        using var document = PresentationDocument.Create(output, PresentationDocumentType.Presentation);
        document.PackageProperties.Title = title;
        document.PackageProperties.Creator = "Ciranda";
        var presentationPart = document.AddPresentationPart();
        var (masterPart, layoutPart) = CreateMasterAndLayout(presentationPart);

        var slideIds = new SlideIdList();
        uint slideId = 256;
        int relationship = 10;
        foreach (var page in pages)
        {
            var slidePart = presentationPart.AddNewPart<SlidePart>($"rId{relationship}");
            slidePart.AddPart(layoutPart);
            var imagePart = slidePart.AddImagePart(ImagePartType.Jpeg, "rIdImg");
            using (var image = new MemoryStream(page.Jpeg))
            {
                imagePart.FeedData(image);
            }

            double scale = SlideWidth / (page.PageWidth * EmuPerPoint);
            var tree = new ShapeTree(
                new NonVisualGroupShapeProperties(new NonVisualDrawingProperties { Id = 1U, Name = string.Empty }, new NonVisualGroupShapeDrawingProperties(), new ApplicationNonVisualDrawingProperties()),
                new GroupShapeProperties(new A.TransformGroup()),
                Picture(2U, "rIdImg", SlideWidth, slideHeight));
            uint shapeId = 3;
            foreach (var line in page.Lines.Where(l => l.Text.Length > 0))
            {
                tree.Append(TextBox(shapeId++, line, scale));
            }

            slidePart.Slide = new Slide(new CommonSlideData(tree), new ColorMapOverride(new A.MasterColorMapping()));
            slideIds.Append(new SlideId { Id = slideId++, RelationshipId = $"rId{relationship}" });
            relationship++;
        }

        presentationPart.Presentation = new Presentation(
            new SlideMasterIdList(new SlideMasterId { Id = 2147483648U, RelationshipId = presentationPart.GetIdOfPart(masterPart) }),
            slideIds,
            new SlideSize { Cx = (int)SlideWidth, Cy = (int)slideHeight },
            new NotesSize { Cx = 6858000, Cy = 9144000 },
            new DefaultTextStyle());
        presentationPart.Presentation.Save();
    }

    private static Picture Picture(uint id, string relationshipId, long width, long height) =>
        new(
            new NonVisualPictureProperties(
                new NonVisualDrawingProperties { Id = id, Name = "Página" },
                new NonVisualPictureDrawingProperties(new A.PictureLocks { NoChangeAspect = true }),
                new ApplicationNonVisualDrawingProperties()),
            new BlipFill(new A.Blip { Embed = relationshipId }, new A.Stretch(new A.FillRectangle())),
            new ShapeProperties(
                new A.Transform2D(new A.Offset { X = 0, Y = 0 }, new A.Extents { Cx = width, Cy = height }),
                new A.PresetGeometry(new A.AdjustValueList()) { Preset = A.ShapeTypeValues.Rectangle }));

    private static Shape TextBox(uint id, PageLine line, double scale)
    {
        long x = (long)(line.Left * EmuPerPoint * scale);
        long y = (long)(line.Top * EmuPerPoint * scale);
        long w = Math.Max(12700, (long)(line.Width * EmuPerPoint * scale * 1.04));
        long h = Math.Max(12700, (long)(line.Height * EmuPerPoint * scale * 1.2));
        int size = (int)Math.Clamp(Math.Round(line.FontSize * scale * 100), 100, 400000);
        return new Shape(
            new NonVisualShapeProperties(
                new NonVisualDrawingProperties { Id = id, Name = $"Texto {id}" },
                new NonVisualShapeDrawingProperties(new A.ShapeLocks()) { TextBox = true },
                new ApplicationNonVisualDrawingProperties()),
            new ShapeProperties(
                new A.Transform2D(new A.Offset { X = x, Y = y }, new A.Extents { Cx = w, Cy = h }),
                new A.PresetGeometry(new A.AdjustValueList()) { Preset = A.ShapeTypeValues.Rectangle },
                new A.NoFill()),
            new TextBody(
                new A.BodyProperties { Wrap = A.TextWrappingValues.None, LeftInset = 0, TopInset = 0, RightInset = 0, BottomInset = 0, Anchor = A.TextAnchoringTypeValues.Top },
                new A.ListStyle(),
                new A.Paragraph(new A.Run(
                    new A.RunProperties(new A.SolidFill(new A.RgbColorModelHex(new A.Alpha { Val = 0 }) { Val = "000000" })) { Language = "pt-BR", FontSize = size, Bold = line.Bold, Dirty = false },
                    new A.Text(line.Text)))));
    }

    private static (SlideMasterPart Master, SlideLayoutPart Layout) CreateMasterAndLayout(PresentationPart presentationPart)
    {
        var masterPart = presentationPart.AddNewPart<SlideMasterPart>("rId1");
        var layoutPart = masterPart.AddNewPart<SlideLayoutPart>("rId1");
        layoutPart.SlideLayout = new SlideLayout(
            new CommonSlideData(EmptyTree()) { Name = "Em branco" },
            new ColorMapOverride(new A.MasterColorMapping()))
        { Type = SlideLayoutValues.Blank, Preserve = true };
        layoutPart.AddPart(masterPart);
        masterPart.SlideMaster = new SlideMaster(
            new CommonSlideData(new Background(new BackgroundStyleReference(new A.SchemeColor { Val = A.SchemeColorValues.Background1 }) { Index = 1001U }), EmptyTree()),
            new ColorMap
            {
                Background1 = A.ColorSchemeIndexValues.Light1, Text1 = A.ColorSchemeIndexValues.Dark1,
                Background2 = A.ColorSchemeIndexValues.Light2, Text2 = A.ColorSchemeIndexValues.Dark2,
                Accent1 = A.ColorSchemeIndexValues.Accent1, Accent2 = A.ColorSchemeIndexValues.Accent2,
                Accent3 = A.ColorSchemeIndexValues.Accent3, Accent4 = A.ColorSchemeIndexValues.Accent4,
                Accent5 = A.ColorSchemeIndexValues.Accent5, Accent6 = A.ColorSchemeIndexValues.Accent6,
                Hyperlink = A.ColorSchemeIndexValues.Hyperlink, FollowedHyperlink = A.ColorSchemeIndexValues.FollowedHyperlink,
            },
            new SlideLayoutIdList(new SlideLayoutId { Id = 2147483649U, RelationshipId = "rId1" }),
            new TextStyles(new TitleStyle(), new BodyStyle(), new OtherStyle()));
        var themePart = masterPart.AddNewPart<ThemePart>("rId5");
        themePart.Theme = Theme();
        presentationPart.AddPart(themePart, "rId5");
        return (masterPart, layoutPart);
    }

    private static ShapeTree EmptyTree() => new(
        new NonVisualGroupShapeProperties(new NonVisualDrawingProperties { Id = 1U, Name = string.Empty }, new NonVisualGroupShapeDrawingProperties(), new ApplicationNonVisualDrawingProperties()),
        new GroupShapeProperties(new A.TransformGroup()));

    private static A.Theme Theme()
    {
        static A.SolidFill Scheme(A.SchemeColorValues v) => new(new A.SchemeColor { Val = v });
        var colors = new A.ColorScheme(
            new A.Dark1Color(new A.SystemColor { Val = A.SystemColorValues.WindowText, LastColor = "000000" }),
            new A.Light1Color(new A.SystemColor { Val = A.SystemColorValues.Window, LastColor = "FFFFFF" }),
            new A.Dark2Color(new A.RgbColorModelHex { Val = "1F497D" }),
            new A.Light2Color(new A.RgbColorModelHex { Val = "EEECE1" }),
            new A.Accent1Color(new A.RgbColorModelHex { Val = "4F81BD" }),
            new A.Accent2Color(new A.RgbColorModelHex { Val = "C0504D" }),
            new A.Accent3Color(new A.RgbColorModelHex { Val = "9BBB59" }),
            new A.Accent4Color(new A.RgbColorModelHex { Val = "8064A2" }),
            new A.Accent5Color(new A.RgbColorModelHex { Val = "4BACC6" }),
            new A.Accent6Color(new A.RgbColorModelHex { Val = "F79646" }),
            new A.Hyperlink(new A.RgbColorModelHex { Val = "0000FF" }),
            new A.FollowedHyperlinkColor(new A.RgbColorModelHex { Val = "800080" }))
        { Name = "Ciranda" };
        var fonts = new A.FontScheme(
            new A.MajorFont(new A.LatinFont { Typeface = "Calibri" }, new A.EastAsianFont { Typeface = string.Empty }, new A.ComplexScriptFont { Typeface = string.Empty }),
            new A.MinorFont(new A.LatinFont { Typeface = "Calibri" }, new A.EastAsianFont { Typeface = string.Empty }, new A.ComplexScriptFont { Typeface = string.Empty }))
        { Name = "Ciranda" };
        A.Outline Line(int width) => new(Scheme(A.SchemeColorValues.PhColor), new A.PresetDash { Val = A.PresetLineDashValues.Solid })
        {
            Width = width, CapType = A.LineCapValues.Flat, CompoundLineType = A.CompoundLineValues.Single, Alignment = A.PenAlignmentValues.Center,
        };
        var format = new A.FormatScheme(
            new A.FillStyleList(Scheme(A.SchemeColorValues.PhColor), Scheme(A.SchemeColorValues.PhColor), Scheme(A.SchemeColorValues.PhColor)),
            new A.LineStyleList(Line(9525), Line(25400), Line(38100)),
            new A.EffectStyleList(new A.EffectStyle(new A.EffectList()), new A.EffectStyle(new A.EffectList()), new A.EffectStyle(new A.EffectList())),
            new A.BackgroundFillStyleList(Scheme(A.SchemeColorValues.PhColor), Scheme(A.SchemeColorValues.PhColor), Scheme(A.SchemeColorValues.PhColor)))
        { Name = "Ciranda" };
        return new A.Theme(new A.ThemeElements(colors, fonts, format), new A.ObjectDefaults(), new A.ExtraColorSchemeList()) { Name = "Ciranda" };
    }
}
