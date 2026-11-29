using System;
using System.Collections.Generic;
using System.Linq;

namespace RevitGeoSuite.FloorPlanExport.Core.Standards;

/// <summary>
/// The settings the <c>GIS Export</c> view template must have, as the issues Revit's reader writes into
/// <see cref="ReadinessCheckSnapshot.ExportPlanTemplateIssues"/>, with their Japanese text. The visibility
/// repair comes in as <c>TemplateRepair.Changes()</c>: "show A, B; hide line style C".
/// </summary>
public static class ExportTemplateIssues
{
    public const string HideImportCategories = "hide import categories";
    public const string CoarseDetailLevel = "set detail level to Coarse";
    public const string CoordinationDiscipline = "set discipline to Coordination";
    public const string ViewRange = "reset view range (cut 1200 mm, top 2300 mm)";
    public const string ClearUnderlay = "clear underlay";
    public const string ShowCompletePhaseFilter = "set phase filter to Show Complete";

    private const string LineStylePrefix = "line style ";

    private static readonly IReadOnlyDictionary<string, string> Japanese = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [HideImportCategories] = "読み込みカテゴリを非表示にする",
        [CoarseDetailLevel] = "詳細レベルを「簡略」にする",
        [CoordinationDiscipline] = "分野を「コーディネーション」にする",
        [ViewRange] = "ビュー範囲を既定に戻す（断面 1200 mm、上 2300 mm）",
        [ClearUnderlay] = "アンダーレイを解除する",
        [ShowCompletePhaseFilter] = "フェーズ フィルタを「完成表示」にする",
    };

    /// <summary>The Japanese text of one issue; an issue this list does not know stays as it is.</summary>
    public static string ToJapanese(string issue)
    {
        if (Japanese.TryGetValue(issue, out string? japanese))
        {
            return japanese;
        }

        string[] parts = issue.Split(new[] { "; " }, StringSplitOptions.None);
        if (parts.All(part => part.StartsWith("show ", StringComparison.Ordinal) || part.StartsWith("hide ", StringComparison.Ordinal)))
        {
            return string.Join("、", parts.Select(part =>
            {
                string names = string.Join("、", part.Substring(5).Split(new[] { ", " }, StringSplitOptions.None).Select(LabelToJapanese));
                return part.StartsWith("show ", StringComparison.Ordinal) ? $"{names} を表示する" : $"{names} を非表示にする";
            }));
        }

        return issue;
    }

    private static string LabelToJapanese(string label) =>
        label.StartsWith(LineStylePrefix, StringComparison.Ordinal) ? "線種 " + label.Substring(LineStylePrefix.Length) : label;
}
