namespace BoardX.UI;

internal static partial class BoardStyle
{
    internal const float Padding = 1f;
    internal const float Gap = .35f;
    internal const float HeaderHeight = 4.5f;
    internal const float ScopeButtonHeight = 4.5f;
    internal const float InformationHeight = 3 * ScopeButtonHeight + 2 * Gap;
    internal const float ColumnHeaderHeight = 3.6f;
    internal const float YouHeight = 5.2f;
    internal const float NavigationHeight = 4.5f;
    internal const float FooterHeight = 3.6f;
    internal const float ControlWidth = 5.5f;
    internal const float ScopeWidth = 15f;
    internal const float StockStatsHeight = 8f;
    internal const float DefaultWidth = 86f;
    internal const int RowCount = 10;
    internal const float RowHeight = 5f;
    internal const float TableHeaderTop = Padding + HeaderHeight + InformationHeight + 2 * Gap;
    private const float ColumnHeaderEnd = TableHeaderTop + ColumnHeaderHeight;
    internal const float NavigationTop = ColumnHeaderEnd + RowCount * RowHeight + YouHeight + 2 * Gap;
    internal const float FooterTop = NavigationTop + NavigationHeight + Gap;
    internal const float ContentHeight = FooterTop + FooterHeight + Padding;
    internal const float BodyFont = 3.4f;
    internal const float LabelFont = 2.4f;

    internal static float RowsTop(bool youAbove) => ColumnHeaderEnd + (youAbove ? YouHeight + Gap : 0);
    internal static float YouTop(bool youAbove) => ColumnHeaderEnd + (youAbove ? 0 : RowCount * RowHeight + Gap);
}
