namespace GpxManager.Models;

public class Track
{
    public string Name { get; init; } = string.Empty;
    public List<TrackPoint> Points { get; init; } = [];

    // Nombre de points de chaque <trkseg>, dans l'ordre : à remettre à jour dès que Points change
    public required int[] SegmentSizes { get; set; }

    // Sans les sauts entre deux segments (GPS arrêté, puis repris plus loin)
    public double DistanceKm
    {
        get
        {
            double total = 0;
            int start = 0;
            foreach (int size in SegmentSizes)
            {
                for (int i = start + 1; i < start + size; i++)
                    total += Haversine(Points[i - 1], Points[i]);
                start += size;
            }
            return total;
        }
    }

    public double? ElevationGainM
    {
        get
        {
            var s = SmoothedElevations();
            if (s == null) return null;
            double gain = 0;
            for (int i = 1; i < s.Length; i++)
                if (s[i] > s[i - 1]) gain += s[i] - s[i - 1];
            return gain;
        }
    }

    public double? ElevationMinM
    {
        get
        {
            var pts = Points.Where(p => p.Elevation.HasValue).Select(p => p.Elevation!.Value).ToList();
            return pts.Count > 0 ? pts.Min() : null;
        }
    }

    public double? ElevationMaxM
    {
        get
        {
            var pts = Points.Where(p => p.Elevation.HasValue).Select(p => p.Elevation!.Value).ToList();
            return pts.Count > 0 ? pts.Max() : null;
        }
    }

    public double? ElevationLossM
    {
        get
        {
            var s = SmoothedElevations();
            if (s == null) return null;
            double loss = 0;
            for (int i = 1; i < s.Length; i++)
                if (s[i] < s[i - 1]) loss += s[i - 1] - s[i];
            return loss;
        }
    }

    // Moyenne glissante sur les altitudes (demi-fenêtre = 20 points)
    // pour éliminer le bruit GPS avant de calculer le dénivelé cumulé.
    private double[]? SmoothedElevations(int half = 20)
    {
        if (Points.All(p => p.Elevation == null)) return null;
        var result = new List<double>(Points.Count);
        for (int i = 0; i < Points.Count; i++)
        {
            double sum = 0; int n = 0;
            for (int j = Math.Max(0, i - half); j <= Math.Min(Points.Count - 1, i + half); j++)
            {
                if (Points[j].Elevation.HasValue) { sum += Points[j].Elevation!.Value; n++; }
            }
            if (n > 0) result.Add(sum / n);   // passage sans altitude : ignoré, pas compté à 0 m
        }
        return [.. result];
    }

    private static double Haversine(TrackPoint a, TrackPoint b)
    {
        const double R = 6371;
        double dLat = ToRad(b.Latitude - a.Latitude);
        double dLon = ToRad(b.Longitude - a.Longitude);
        double h = Math.Sin(dLat / 2) * Math.Sin(dLat / 2)
                 + Math.Cos(ToRad(a.Latitude)) * Math.Cos(ToRad(b.Latitude))
                 * Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
        return R * 2 * Math.Asin(Math.Sqrt(h));
    }

    private static double ToRad(double deg) => deg * Math.PI / 180;
}
