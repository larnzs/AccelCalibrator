using Godot;
using ValTrainer.Analysis;

namespace ValTrainer.UI;

/// <summary>
/// Lightweight global glossary pass. It adds native Godot hover tooltips to technical labels / panels
/// without replacing explicitly-authored tooltip text on a screen.
/// </summary>
public partial class MetricTooltipScanner : Node
{
    double elapsed;

    public static void Install(Node owner)
    {
        if (owner.GetNodeOrNull<MetricTooltipScanner>("MetricTooltipScanner") != null) return;
        var scanner = new MetricTooltipScanner
        {
            Name = "MetricTooltipScanner",
            ProcessMode = Node.ProcessModeEnum.Always,
        };
        owner.AddChild(scanner);
    }

    public override void _Process(double delta)
    {
        elapsed += delta;
        if (elapsed < 0.7) return;
        elapsed = 0;
        var tree = GetTree();
        var root = tree?.CurrentScene ?? tree?.Root;
        if (root != null) AttachDeep(root);
    }

    static void AttachDeep(Node node)
    {
        switch (node)
        {
            case Label label when string.IsNullOrWhiteSpace(label.TooltipText):
            {
                string? help = RunMetricCatalog.TooltipForVisibleText(label.Text);
                if (!string.IsNullOrWhiteSpace(help)) label.TooltipText = help;
                break;
            }
            case Button button when string.IsNullOrWhiteSpace(button.TooltipText):
            {
                string? help = RunMetricCatalog.TooltipForVisibleText(button.Text);
                if (!string.IsNullOrWhiteSpace(help)) button.TooltipText = help;
                break;
            }
            case VPanel panel when string.IsNullOrWhiteSpace(panel.TooltipText):
            {
                string? help = RunMetricCatalog.TooltipForVisibleText(panel.Title);
                if (!string.IsNullOrWhiteSpace(help)) panel.TooltipText = help;
                break;
            }
            case SectionLabel section when string.IsNullOrWhiteSpace(section.TooltipText):
            {
                string? help = RunMetricCatalog.TooltipForVisibleText(section.Text);
                if (!string.IsNullOrWhiteSpace(help)) section.TooltipText = help;
                break;
            }
        }

        foreach (Node child in node.GetChildren())
            AttachDeep(child);
    }
}
