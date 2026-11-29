using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Playwright;

namespace RevitGeoSuite.UiTestRunner;

/// <summary>
/// The ra-japanese scenario (RA): the readiness checklist reads in Japanese once a person picks 日本語
/// in Settings, without reopening the page, and the Import page has one name. Step ids RA.*. It changes
/// nothing in the model; the page goes back to the language it had at the end.
/// </summary>
internal sealed partial class GisStandardRun
{
    private const string SharedParametersGroupJa = "共有パラメータと標準";

    // QA schedules and the GIS Export view template keep their Revit names as titles
    // (the ids of TemplateStandardDefinitions.QaSchedules and the view template check).
    private static readonly Regex NamedInRevit = new("^(qa-schedule-floors|qa-schedule-circulation|qa-schedule-doors|view-template-export-plan)$");

    // Names and values the text quotes: 'name', 「button」, (list), （list）, and what follows a full-width colon.
    private static readonly Regex QuotedData = new("'[^']*'|「[^」]*」|\\([^)]*\\)|（[^）]*）|：.*$");

    // Three plain English words in a row, once quoted data is set aside, is an English sentence left in.
    private static readonly Regex EnglishRun = new(@"\b[A-Za-z][A-Za-z'-]*(?:\s+[A-Za-z][A-Za-z'-]*){2,}");

    private async Task JapaneseTextSteps()
    {
        string before = await Shell.UseEnglishAsync();
        try
        {
            await Step("RA.1", "In English the checklist and the Import heading read in English", EnglishText);
            await Step("RA.2", "Picking 日本語 in Settings turns the checklist Japanese without reopening the page", SwitchToJapanese);
            await Step("RA.3", "The Import heading is データのインポート, as in the sidebar", JapaneseImportHeading);
        }
        finally
        {
            await Shell.RpcAsync("localization.setLanguage", new { language = before });
            await Shell.Page.ReloadAsync();
        }
    }

    private async Task EnglishText(StepResult step)
    {
        await Shell.GoToAsync("/gis-standard");
        step.Check(await Shell.ShowsAsync(Shell.Text("Shared parameters & standard")), "The checklist shows the group Shared parameters & standard.");
        JsonNode readiness = (await Shell.RpcAsync("gisStandard.inspect", new { stationFolder = string.Empty }))?["readiness"]
            ?? throw new InvalidOperationException("gisStandard.inspect returned no readiness.");
        List<string> japanese = ReadinessTexts(readiness).Where(text => HasJapanese(text.Text)).Select(text => text.Where).ToList();
        step.Check(japanese.Count == 0, $"No checklist text is Japanese in English ({string.Join(", ", japanese)}).");

        await Shell.GoToAsync("/import");
        step.Check(await Shell.ShowsAsync(Shell.Page.GetByRole(AriaRole.Heading, new() { Name = "Import data", Exact = true })), "The Import page heading is Import data.");
        await Shot(step, "ra-import-en");
    }

    private async Task SwitchToJapanese(StepResult step)
    {
        await Shell.GoToAsync("/gis-standard");
        await Shell.ShowsAsync(Shell.Text("Shared parameters & standard"));
        await Shell.Page.GetByRole(AriaRole.Button, new() { Name = "Settings" }).ClickAsync();
        await Shell.Page.GetByRole(AriaRole.Radio, new() { Name = "日本語", Exact = true }).ClickAsync();
        await Shell.Page.Keyboard.PressAsync("Escape");
        if (!step.Check(await Shell.ShowsAsync(Shell.Text(SharedParametersGroupJa)), $"The checklist shows the group {SharedParametersGroupJa} without a reload."))
        {
            await Shot(step, "ra-gis-ja-missing");
            return;
        }

        await Shot(step, "ra-gis-ja");
        JsonNode readiness = (await Shell.RpcAsync("gisStandard.inspect", new { stationFolder = string.Empty }))?["readiness"]
            ?? throw new InvalidOperationException("gisStandard.inspect returned no readiness.");
        List<(string Where, string Text)> texts = ReadinessTexts(readiness).ToList();
        List<string> english = texts.Where(text => !ReadsInJapanese(text.Text)).Select(text => $"{text.Where}: {text.Text}").ToList();
        step.Note($"{texts.Count} checklist texts read.");
        step.Check(english.Count == 0, $"Every group title, check title and detail, and Prepare Template line is Japanese ({string.Join(" | ", english)}).");
    }

    private async Task JapaneseImportHeading(StepResult step)
    {
        await Shell.GoToAsync("/import");
        step.Check(await Shell.ShowsAsync(Shell.Page.GetByRole(AriaRole.Heading, new() { Name = "データのインポート", Exact = true })), "The Import page heading is データのインポート.");
        await Shot(step, "ra-import-ja");
    }

    private static bool ReadsInJapanese(string text) =>
        HasJapanese(text) && !EnglishRun.IsMatch(QuotedData.Replace(text, " "));

    private static IEnumerable<(string Where, string Text)> ReadinessTexts(JsonNode readiness)
    {
        foreach (JsonNode? line in readiness["prepareTemplateLines"]?.AsArray() ?? new JsonArray())
        {
            yield return ("Prepare Template line", line?.GetValue<string>() ?? string.Empty);
        }

        foreach (JsonNode? group in readiness["groups"]?.AsArray() ?? new JsonArray())
        {
            string groupId = group?["id"]?.GetValue<string>() ?? "?";
            yield return ($"group {groupId}", group?["title"]?.GetValue<string>() ?? string.Empty);
            foreach (JsonNode? item in group?["items"]?.AsArray() ?? new JsonArray())
            {
                string itemId = item?["id"]?.GetValue<string>() ?? "?";
                if (!NamedInRevit.IsMatch(itemId))
                {
                    yield return ($"{itemId} title", item?["title"]?.GetValue<string>() ?? string.Empty);
                }

                yield return ($"{itemId} detail", item?["detail"]?.GetValue<string>() ?? string.Empty);
            }
        }
    }
}
