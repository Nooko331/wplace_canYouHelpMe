using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using WplaceColorWatch;

namespace Wplace.Desktop;

public sealed partial class MainWindow
{
    private readonly Slider maskOpacity = new()
    {
        Name = "MaskOpacitySlider", Minimum = 0, Maximum = 100, Value = 100,
        TickFrequency = 1, IsSnapToTickEnabled = true, SmallChange = 1, LargeChange = 10,
        MinHeight = 40, VerticalAlignment = VerticalAlignment.Center
    };
    private readonly NumberField opacityInput = new("MaskOpacity", "蒙版不透明度百分比", 100, 94, minimum: 0, suffix: "%") { Maximum = 100 };
    private readonly List<(MaskSource Source, RadioButton Button)> maskSources = [];
    private int opacityEdits;

    private Control BuildMaskSection()
    {
        var sources = Ui.Row(Section("layers", "蒙版来源"));
        foreach (var source in new[] { MaskSource.BlueMarble, MaskSource.Official })
        {
            var label = source == MaskSource.Official ? "官方蒙版" : "Blue Marble";
            var radio = new RadioButton { Content = label, GroupName = "MaskSource", Name = "FullMask" + source };
            AutomationProperties.SetName(radio, label);
            AutomationProperties.SetAutomationId(radio, radio.Name);
            radio.Click += (_, _) => Run(async () =>
            {
                try { await Engine.SetMaskSourceAsync(source); }
                finally { ApplyState(Engine.Snapshot); }
            });
            sources.Children.Add(radio);
            editable.Add(radio);
            maskSources.Add((source, radio));
        }
        AutomationProperties.SetName(maskOpacity, "蒙版不透明度");
        AutomationProperties.SetAutomationId(maskOpacity, maskOpacity.Name);
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 12 };
        row.Children.Add(Ui.Text("不透明度", 14, true));
        Grid.SetColumn(maskOpacity, 1);
        row.Children.Add(maskOpacity);
        Grid.SetColumn(opacityInput, 2);
        row.Children.Add(opacityInput);
        editable.Add(maskOpacity);
        editable.Add(opacityInput);
        maskOpacity.ValueChanged += (_, _) =>
        {
            int percent = (int)Math.Round(maskOpacity.Value);
            opacityInput.UpdateValue(percent, force: true);
            if (applying || !initialStateApplied) return;
            opacityEdits++;
            Run(async () =>
            {
                try { await Engine.SetMaskOpacityAsync(percent); }
                finally
                {
                    if (--opacityEdits == 0) ApplyState(Engine.Snapshot);
                }
            });
        };
        maskOpacity.PointerWheelChanged += (_, e) =>
        {
            if (e.Delta.Y == 0) return;
            maskOpacity.Value = Math.Clamp(maskOpacity.Value + Math.Sign(e.Delta.Y), 0, 100);
            e.Handled = true;
        };
        opacityInput.Committed += percent => maskOpacity.Value = percent;
        return Ui.Column(sources, row,
            Ui.Note("Blue Marble 通常为 100% 不透明，官方蒙版请按网页设置调整。"));
    }
}
