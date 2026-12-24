namespace BatteriesRecharged.Server;

/// <summary>
/// Permanent IDs for every item this mod adds, plus the vanilla IDs we use.
///
/// NEVER change a new-item ID once a version has been played. Profiles save items by ID,
/// so changing one makes those items vanish (or break the profile).
/// </summary>
public static class ItemIds
{
    // ---- New items added by this mod (randomly generated, reserved 2026-11-30) ----
    public const string CR123A        = "c6a9333ec824665bb8fea284";
    public const string CR2032        = "2ce3df847bd3dfb42dcb699a";
    public const string AAA           = "11b5e7e0198a55a24fce9c0b";
    public const string RCR123A       = "9fecfae334987a86add19da4"; // rechargeable
    public const string NiMH_AA       = "5095364572822821c3033f4c"; // rechargeable
    public const string NiMH_AAA      = "9977d5ed2db0e2369915f8b7"; // rechargeable
    public const string Li18650       = "446f69514b50fb543d2cfbaf"; // rechargeable
    // RETIRED 2026-12-01: the portable Battery Charger item was removed (replaced by the Charging Station hideout area).
    // Don't reuse this ID for anything else.
    public const string BatteryCharger = "b02b6db8b5bd251289e9bdce";

    // SPT 5.0 only (reserved 2026-12-22): sizes that only red dots take
    public const string CR1632        = "ef1e263266dfadabc26f4001";
    public const string CR1225        = "311bbb8f5e4d020ce0de1118";
    public const string Lithium13N    = "dedee526d8b686b660b74639"; // 1/3N (DL1/3N)

    // Battery packs (disposable batteries only)
    public const string PackCR123A    = "2c3cd8c960d209a50920263e";
    public const string PackCR2032    = "70108fc11f472643535369c5";
    public const string PackAAA       = "65552ba1469d188fbee6bb19";
    public const string PackAA        = "ce6a4e1208f5ca7bd241ecae";
    public const string PackD         = "ce43d814c852670fefc8583a";
    public const string PackCR1632    = "f7c157e8ccd97a39689c14ea"; // 5.0 only
    public const string PackCR1225    = "d05785399a0c162b5e82eb5d"; // 5.0 only
    public const string Pack13N       = "0acf96521acdcd77ffdfc773"; // 5.0 only
    // Spare: 4aef18302d02d5bbeeb8cc4b

    // Wireless devices (reserved 2026-12-14)
    public const string SealedCell    = "2dbd04858739f0cd05871905"; // built-in cell inside every wireless device
    // RETIRED 2026-12-14: the cloned "Wireless earbuds headset" was removed; the real Peltor TEP-300 is used instead.
    // Don't reuse this ID for anything else.
    public const string WirelessEarbudsRetired = "dd685cd30c6370eea92c9a2d";
    // Spare: 81a9bdcd38a01dea13dc272c, a51a96ab78179a83ae7da449

    // Tools
    public const string Multimeter    = "95e1091b5ffbbe144822c732"; // own charge, measures batteries

    // ---- Vanilla items ----
    public const string AABattery     = "5672cb124bdc2d1a0f8b4568";
    public const string DBattery      = "5672cb304bdc2dc2088b456a";
    public const string SimpleWallet  = "5783c43d2459774bbe137486"; // cloned to make battery packs
    public const string GasAnalyzer   = "590a3efd86f77437d351a25b"; // cloned to make the multimeter
    public const string PeltorTep300  = "68bf405779c8186398099017"; // wireless earbuds/earplug
    public const string FlirRs32      = "5d1b5e94d7ad1a2b865a96b0";
    public const string UltimaCamera  = "606f2696f2cb2e02a42aceb1"; // MP-155 Ultima thermal camera
    public const string CycloneShakhin = "67641b461c2eb66ade05dba6";

    // ---- Vanilla categories ----
    public const string FunctionalModCategory     = "550aa4154bdc2dd8348b456b"; // item parent with slots, for S&M PRT's radios
    public const string BatteryCategory          = "57864ee62459775490116fc1"; // item parent "Battery"
    public const string HandbookElectronics      = "5b47574386f77428ca22b2ed"; // handbook folder for batteries
    public const string ElectronicsCategory      = "57864a66245977548f04a81f"; // item parent "Electronics" (a BarterItem: it can hold a charge)
}
