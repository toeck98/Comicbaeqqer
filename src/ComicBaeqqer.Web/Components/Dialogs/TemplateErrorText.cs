using ComicBaeqqer.Core.Templates;

namespace ComicBaeqqer.Web.Components.Dialogs;

/// <summary>
/// German texts for template errors (plan 15 "Fehlertexte ungültiger Vorlagen auf Deutsch"): the template parser reports a
/// <see cref="TemplateErrorCode"/>, the UI translates it. Used by the rename dialogs and the folder sort overview.
/// </summary>
public static class TemplateErrorText
{
    /// <summary>German text of a template error incl. the position ("... (an Zeichen 5)"); unknown codes fall back to the English detail.</summary>
    public static string German(TemplateErrorInfo error)
    {
        ArgumentNullException.ThrowIfNull(error);
        var text = error.Code switch
        {
            TemplateErrorCode.SingleOpenBrace => "Einzelne öffnende Klammer „{“ (für das Zeichen selbst „{{“ schreiben)",
            TemplateErrorCode.MissingCloseBrace => "Die schließende Klammer „}“ fehlt vor dem Ende der Vorlage",
            TemplateErrorCode.SingleCloseBrace => "Einzelne schließende Klammer „}“ (für das Zeichen selbst „}}“ schreiben)",
            TemplateErrorCode.UnexpectedOpenBrace => "Unerwartete Klammer „{“ im Feldnamen",
            TemplateErrorCode.MissingConversion => "Nach „!“ fehlt die Umwandlung (z. B. {series!u})",
            TemplateErrorCode.MissingColonAfterConversion => "Nach der Umwandlung muss „:“ oder „}“ folgen",
            TemplateErrorCode.NumericFieldName => "Eine Zahl ist als Feldname nicht erlaubt",
            TemplateErrorCode.RecursionTooDeep => "Die Vorlage ist zu tief verschachtelt",
            TemplateErrorCode.UnknownField => $"Unbekanntes Feld „{{{error.Argument}}}“",
            TemplateErrorCode.CannotResolveField => $"Das Feld „{error.Argument}“ kann nicht aufgelöst werden",
            TemplateErrorCode.UnknownConversion => $"Unbekannte Umwandlung „{error.Argument}“ (erlaubt sind u, l, c, S, t, j, R, C, s, r, a und 0–9)",
            TemplateErrorCode.InvalidFormat => "Ungültige Formatangabe nach „:“ (Technische Meldung: " + error.Argument + ")",
            _ => "Die Vorlage ist fehlerhaft (Technische Meldung: " + error.Message + ")",
        };
        return error.Position is { } position ? $"{text} (an Zeichen {position + 1})" : text;
    }

    /// <summary>
    /// German text for the template alert: the translated detail when the service reported one, else the plain message
    /// (older or substituted services only set the string).
    /// </summary>
    public static string German(TemplateErrorInfo? detail, string? message) =>
        detail is not null ? German(detail) : message ?? string.Empty;
}
