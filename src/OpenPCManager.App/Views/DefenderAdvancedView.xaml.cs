using System.Windows;
using System.Windows.Controls;

namespace OpenPCManager.App.Views;

public partial class DefenderAdvancedView : UserControl
{
    public static readonly DependencyProperty SectionModeProperty = DependencyProperty.Register(
        nameof(SectionMode),
        typeof(string),
        typeof(DefenderAdvancedView),
        new PropertyMetadata("All", (d, _) => ((DefenderAdvancedView)d).ApplySectionMode()));

    public DefenderAdvancedView()
    {
        InitializeComponent();
        ApplySectionMode();
    }

    /// <summary>
    /// Controls which section is rendered: "All" (standalone default), "Policy" (Exclusions/ASR/CFA
    /// without duplicate PageHeader), or "Audit" (Events &amp; Persistence only).
    /// </summary>
    public string SectionMode
    {
        get => (string)GetValue(SectionModeProperty);
        set => SetValue(SectionModeProperty, value);
    }

    private void ApplySectionMode()
    {
        var mode = SectionMode ?? "All";
        var isPolicyOnly = string.Equals(mode, "Policy", StringComparison.OrdinalIgnoreCase);
        var isAuditOnly = string.Equals(mode, "Audit", StringComparison.OrdinalIgnoreCase);
        var isAll = !isPolicyOnly && !isAuditOnly;

        if (StandaloneHeader is not null)
        {
            StandaloneHeader.Visibility = isAll ? Visibility.Visible : Visibility.Collapsed;
        }

        if (PolicyChrome is not null)
        {
            PolicyChrome.Visibility = isAll || isPolicyOnly ? Visibility.Visible : Visibility.Collapsed;
        }

        if (EventsTabButton is not null)
        {
            EventsTabButton.Visibility = isAll ? Visibility.Visible : Visibility.Collapsed;
        }

        if (PolicySections is not null)
        {
            PolicySections.Visibility = isAll || isPolicyOnly ? Visibility.Visible : Visibility.Collapsed;
        }

        if (AuditSectionHost is not null)
        {
            AuditSectionHost.Visibility = isAll || isAuditOnly ? Visibility.Visible : Visibility.Collapsed;
        }

        if (AuditSubtabPanel is not null)
        {
            AuditSubtabPanel.Visibility = isAuditOnly ? Visibility.Visible : Visibility.Collapsed;
        }
    }
}
