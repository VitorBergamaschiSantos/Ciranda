using Ciranda.Core.Catalog;
using Ciranda.Core.Wheel;

namespace Ciranda.Core.Tests;

public class SliceGateTests
{
    [Fact]
    public void Gate_disables_enabled_slices_with_its_reason()
    {
        var items = new[] { FileClassifier.Classify(@"C:\in\a.pdf", false) };
        SliceGate gate = (_, _, slice) => slice.Id == "docx" ? "Ainda não disponível nesta versão da Ciranda." : null;

        var wheel = WheelBuilder.Build(WheelKind.Convert, items, new FakeEngines(), gate);

        var docx = wheel.Slices.Single(s => s.Id == "docx");
        docx.Enabled.Should().BeFalse();
        docx.DisabledReason.Should().Be("Ainda não disponível nesta versão da Ciranda.");
        wheel.Slices.Where(s => s.Id != "docx").Should().OnlyContain(s => s.Enabled);
    }

    [Fact]
    public void Gate_does_not_override_an_engine_reason()
    {
        using var _ = new CultureScope("pt-BR");
        var items = new[] { FileClassifier.Classify(@"C:\in\deck.pptx", false) };
        SliceGate gate = (_, _, _) => "gate";

        var wheel = WheelBuilder.Build(WheelKind.Convert, items, new FakeEngines(EngineId.PowerPoint, EngineId.LibreOffice), gate);

        wheel.Slices.Should().OnlyContain(s => !s.Enabled && s.DisabledReason!.StartsWith("Requer"));
    }
}
