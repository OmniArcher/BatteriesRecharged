namespace BatteriesRecharged.Client;

/// <summary>
/// Extra display options for the F12 menu (BepInEx ConfigurationManager). The menu finds this class by its name and
/// reads its fields, so the name and field names must stay as they are. Pass an instance as a ConfigDescription tag.
/// Only the fields we use are here; null means "use the default".
/// </summary>
internal sealed class ConfigurationManagerAttributes
{
    /// <summary>Show the setting only when "Advanced settings" is ticked in the F12 menu.</summary>
    public bool? IsAdvanced;

    /// <summary>Order inside its section: higher numbers come first.</summary>
    public int? Order;

    /// <summary>Show the setting greyed out: it can't be changed in the menu.</summary>
    public bool? ReadOnly;
}
