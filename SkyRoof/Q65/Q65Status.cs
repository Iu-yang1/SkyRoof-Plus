namespace SkyRoof;

internal sealed record Q65Status(string Key, params object?[] Arguments)
{
    internal string Format() => UiLocalizationService.Format("Q65." + Key, Arguments);
}
