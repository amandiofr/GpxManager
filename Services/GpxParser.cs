using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using GpxManager.Models;

namespace GpxManager.Services;

public static class GpxParser
{
    private static readonly XNamespace Ns11 = "http://www.topografix.com/GPX/1/1";

    public static (GpxFile file, XDocument doc) Parse(string filePath)
    {
        var doc = LoadXml(filePath);
        if (!string.Equals(doc.Root?.Name.LocalName, "gpx", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Ce n'est pas un fichier GPX.");
        return (ReadDocument(doc, filePath, Path.GetFileName(filePath)), doc);
    }

    private static GpxFile ReadDocument(XDocument doc, string filePath, string fileName)
    {
        var root = doc.Root!;
        var ns = root.Name.Namespace;   // GPX 1.1, 1.0, ou aucun pour certains fichiers

        var tracks = root.Elements(ns + "trk")
            .Select(ParseTrack)
            .ToList();

        var waypoints = root.Elements(ns + "wpt")
            .Select(wpt => ParseWaypoint(wpt, ns))
            .ToList();

        var author = root.Element(ns + "metadata")?.Element(ns + "author")?.Element(ns + "name")?.Value
                  ?? root.Element(ns + "author")?.Value;

        return new GpxFile
        {
            FilePath = filePath,
            FileName = fileName,
            Author = author,
            Tracks = tracks,
            Waypoints = waypoints
        };
    }

    // Nouveau document avec une copie de ces <trk>, qui peuvent venir de plusieurs fichiers
    public static (GpxFile file, XDocument doc) BuildFromTracks(IEnumerable<XElement> trks)
    {
        var (empty, doc) = NewEmpty();
        foreach (var trk in trks)
            AddTrack(doc, CopyTrack(trk));
        return (ReadDocument(doc, "", empty.FileName), doc);
    }

    // Copie autonome d'un <trk> : emporte les préfixes déclarés à la racine qu'il utilise (gpxtpx…)
    public static XElement CopyTrack(XElement trk)
    {
        var copy = new XElement(trk);
        var used = copy.DescendantsAndSelf()
            .SelectMany(e => e.Attributes().Select(a => a.Name.NamespaceName).Append(e.Name.NamespaceName))
            .ToHashSet();
        foreach (var decl in trk.Document!.Root!.Attributes().Where(IsPrefixDeclaration))
            if (used.Contains(decl.Value) && copy.Attribute(decl.Name) == null)
                copy.Add(new XAttribute(decl));
        return copy;
    }

    // Ajoute au document une copie d'un <trk> obtenu par CopyTrack, et la rend
    public static XElement AddTrack(XDocument doc, XElement trk)
    {
        var root = doc.Root!;
        var ns   = root.Name.Namespace;
        var from = trk.Name.Namespace;
        var copy = new XElement(trk);

        // Trace d'un fichier GPX d'une autre version : ses balises passent dans celle du document
        if (from != ns)
        {
            copy.DescendantsAndSelf().Attributes("xmlns").Where(a => a.Value == from.NamespaceName).Remove();
            foreach (var e in copy.DescendantsAndSelf().Where(e => e.Name.Namespace == from))
                e.Name = ns + e.Name.LocalName;
        }

        // Préfixes déclarés une seule fois, à la racine, sauf si elle emploie déjà le même pour autre chose
        foreach (var decl in copy.Attributes().Where(IsPrefixDeclaration).ToList())
        {
            if (root.Attribute(decl.Name) is not { } existing) root.Add(new XAttribute(decl));
            else if (existing.Value != decl.Value) continue;
            decl.Remove();
        }

        // Le format veut les <trk> avant l'éventuel <extensions> du fichier
        if (root.Elements(ns + "trk").LastOrDefault() is { } last) last.AddAfterSelf(copy);
        else if (root.Element(ns + "extensions") is { } ext)       ext.AddBeforeSelf(copy);
        else                                                       root.Add(copy);
        return copy;
    }

    private static bool IsPrefixDeclaration(XAttribute a) =>
        a.IsNamespaceDeclaration && a.Name.Namespace == XNamespace.Xmlns;

    public static (GpxFile file, XDocument doc) NewEmpty()
    {
        var ns  = Ns11;
        var doc = new XDocument(
            new XDeclaration("1.0", "UTF-8", null),
            new XElement(ns + "gpx",
                new XAttribute("version", "1.1"),
                new XAttribute("creator", "GpxManager"),
                new XAttribute(XNamespace.Xmlns + "xsi", "http://www.w3.org/2001/XMLSchema-instance")));
        var file = new GpxFile { FileName = "Sans titre.gpx", FilePath = "" };
        return (file, doc);
    }

    private static XDocument LoadXml(string filePath)
    {
        try
        {
            return XDocument.Load(filePath);
        }
        catch (System.Xml.XmlException)
        {
            // Certains fichiers GPX ont des préfixes non déclarés (ex: geotracker:)
            // On les détecte et on les ajoute comme namespaces fictifs dans la balise racine
            var text = File.ReadAllText(filePath);

            var used = Regex.Matches(text, @"</?([a-zA-Z][a-zA-Z0-9_]*):[\w]")
                           .Cast<Match>().Select(m => m.Groups[1].Value)
                           .Distinct().ToHashSet();
            var declared = Regex.Matches(text, @"xmlns:([a-zA-Z][a-zA-Z0-9_]*)")
                               .Cast<Match>().Select(m => m.Groups[1].Value)
                               .ToHashSet();
            declared.UnionWith(new[] { "xml", "xmlns" });

            var missing = used.Except(declared).ToList();
            if (missing.Count == 0) throw;

            var decls = string.Join(" ", missing.Select(p => $"xmlns:{p}=\"urn:{p}\""));
            var fixed_ = Regex.Replace(text, @"(<gpx\b)", $"$1 {decls}", RegexOptions.IgnoreCase);
            return XDocument.Parse(fixed_);
        }
    }

    public static Track ParseTrack(XElement trk)
    {
        var ns = trk.Name.Namespace;
        var name = trk.Element(ns + "name")?.Value ?? "Sans nom";
        var points = trk.Elements(ns + "trkseg")
            .SelectMany(seg => seg.Elements(ns + "trkpt"))
            .Select(pt => ParseTrackPoint(pt, ns))
            .ToList();

        return new Track { Name = name, Points = points, SegmentSizes = SegmentSizes(trk.Elements(ns + "trkseg")) };
    }

    public static int[] SegmentSizes(IEnumerable<XElement> segments) =>
        segments.Select(seg => seg.Elements(seg.Name.Namespace + "trkpt").Count()).ToArray();

    private static TrackPoint ParseTrackPoint(XElement pt, XNamespace ns)
    {
        var lat = double.Parse(pt.Attribute("lat")!.Value, CultureInfo.InvariantCulture);
        var lon = double.Parse(pt.Attribute("lon")!.Value, CultureInfo.InvariantCulture);
        var time = DateTime.TryParse(pt.Element(ns + "time")?.Value, CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind, out var t) ? t : (DateTime?)null;

        return new TrackPoint { Latitude = lat, Longitude = lon, Elevation = ParseElevation(pt, ns), Time = time };
    }

    // Altitude absente, vide ou illisible : inconnue, sans refuser tout le fichier
    private static double? ParseElevation(XElement pt, XNamespace ns) =>
        double.TryParse(pt.Element(ns + "ele")?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var ele)
        && double.IsFinite(ele) ? ele : null;

    private static Waypoint ParseWaypoint(XElement wpt, XNamespace ns)
    {
        var lat = double.Parse(wpt.Attribute("lat")!.Value, CultureInfo.InvariantCulture);
        var lon = double.Parse(wpt.Attribute("lon")!.Value, CultureInfo.InvariantCulture);

        return new Waypoint
        {
            Name = wpt.Element(ns + "name")?.Value ?? "Waypoint",
            Latitude = lat,
            Longitude = lon,
            Elevation = ParseElevation(wpt, ns),
            Description = wpt.Element(ns + "desc")?.Value,
            Symbol = wpt.Element(ns + "sym")?.Value
        };
    }
}
