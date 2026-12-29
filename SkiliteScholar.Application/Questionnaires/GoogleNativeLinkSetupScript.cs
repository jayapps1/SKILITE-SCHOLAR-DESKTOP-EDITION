using System.Text.Json;

namespace SkiliteScholar.Application.Questionnaires;

/// <summary>Generates an optional, fixed researcher-reviewed Apps Script; the desktop never executes it.</summary>
public static class GoogleNativeLinkSetupScript
{
    public static string Build(string formId, string? spreadsheetId, bool simulated)
    {
        static void Validate(string value)
        {
            if (value.Length is < 10 or > 200 || value.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-')))
                throw new ArgumentException("Use a valid Google resource identity, not a URL or script fragment.");
        }
        Validate(formId);
        if (!string.IsNullOrWhiteSpace(spreadsheetId)) Validate(spreadsheetId);
        var title = (simulated ? GooglePublicationCompiler.SimulationLabel + " — " : "") + "Skilite native responses";
        return $$"""
            // OPTIONAL SETUP: review this exact script and run it in your own authorised Google Apps Script project.
            // Never deploy as a web app. No public endpoint, sharing change, respondent read, trigger, token or API key is used.
            // Use the same script project when retrying: its private user properties retain a newly created spreadsheet ID.
            function configureSkiliteNativeResponses() {
              const formId = {{JsonSerializer.Serialize(formId)}};
              const requestedSheetId = {{JsonSerializer.Serialize(string.IsNullOrWhiteSpace(spreadsheetId) ? null : spreadsheetId)}};
              const form = FormApp.openById(formId);
              const existingId = form.getDestinationId();
              if (existingId && requestedSheetId && existingId !== requestedSheetId) {
                throw new Error('A different response destination already exists. Preserve it and review the change manually.');
              }
              const receipts = PropertiesService.getUserProperties();
              const key = 'skilite-native-destination-' + formId;
              let sheetId = existingId || requestedSheetId || receipts.getProperty(key);
              if (!sheetId) {
                sheetId = SpreadsheetApp.create({{JsonSerializer.Serialize(title)}}).getId();
                receipts.setProperty(key, sheetId);
              }
              SpreadsheetApp.openById(sheetId); // Confirms access before the explicit destination operation.
              if (!existingId) form.setDestination(FormApp.DestinationType.SPREADSHEET, sheetId);
              if (form.getDestinationId() !== sheetId) throw new Error('Native destination was not confirmed. Retain the resources and review.');
              return { formId: formId, spreadsheetId: sheetId, nativeLinked: true };
            }
            """;
    }
}
