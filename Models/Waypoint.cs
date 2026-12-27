namespace GpxManager.Models;

public class Waypoint
{
    public string Name { get; init; } = string.Empty;
    public double Latitude { get; init; }
    public double Longitude { get; init; }
    public double? Elevation { get; init; }
    public string? Description { get; init; }
    public string? Symbol { get; init; }

    // Garmin : "Parking Area" ; autres outils : "Parking", "parking"...
    public bool IsParking =>
        SymbolHas("parking")
        || Name.StartsWith("Parking", StringComparison.OrdinalIgnoreCase);

    // Arrivée : symbole Garmin "Flag, Red" (ou tout "Flag"), "Finish", "Arrival"
    public bool IsFinish =>
        !IsParking && (SymbolHas("flag") || SymbolHas("finish") || SymbolHas("arrival"));

    // Arrêt photo : symboles Garmin "Scenic Area" / "Lookout", ou "Photo", "Camera", "Viewpoint"
    // Priorité commune avec BLRando : parking > arrivée > photo
    public bool IsPhoto =>
        !IsParking && !IsFinish && (SymbolHas("photo") || SymbolHas("camera") || SymbolHas("scenic")
                       || SymbolHas("lookout") || SymbolHas("viewpoint"));

    private bool SymbolHas(string s) =>
        Symbol?.Contains(s, StringComparison.OrdinalIgnoreCase) ?? false;
}
