using Microsoft.Win32;
using BruTile.Predefined;
using BruTile.Web;
using System.Windows;
using System.Windows.Controls;
using System.Xml.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GpxManager.Models;
using GpxManager.Services;
using Mapsui;
using Mapsui.Layers;
using Mapsui.Nts;
using Mapsui.Projections;
using Mapsui.Styles;
using Mapsui.Tiling;
using Mapsui.Tiling.Layers;
using NetTopologySuite.Geometries;
using System.Collections.ObjectModel;

namespace GpxManager.ViewModels;

public enum MapSource { Map, Satellite, Topo }

public partial class GpxFileViewModel : ObservableObject
{
    public GpxFile File { get; private set; }
    public string TabTitle => IsDirty ? $"* {File.FileName}" : File.FileName;
    public Mapsui.Map Map { get; }
    public MRect? TrackExtent => ComputeExtent();

    // Lu à l'ouverture et gardé en mémoire : le fichier peut être déplacé ou modifié pendant l'édition
    private readonly XDocument _doc;
    private bool _isDirty;
    public bool IsDirty
    {
        get => _isDirty;
        private set
        {
            if (_isDirty == value) return;
            _isDirty = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(TabTitle));
            SaveCommand.NotifyCanExecuteChanged();
        }
    }

    private void MarkDirty()
    {
        _gpxText = null;
        IsDirty   = true;
        OnPropertyChanged(nameof(GpxText));
        OnPropertyChanged(nameof(HasStrippableTags));
    }

    private bool CanSave() => IsDirty;

    [RelayCommand(CanExecute = nameof(CanSave))]
    private void Save()
    {
        // Fichier jamais enregistré, ou déplacé / supprimé depuis son ouverture : demander où écrire
        string path = File.FilePath;
        if (!System.IO.File.Exists(path))
        {
            var dlg = new SaveFileDialog { Filter = "GPX|*.gpx", FileName = File.FileName };
            if (path.Length > 0) dlg.Title = "Fichier d'origine introuvable : enregistrer sous";
            if (dlg.ShowDialog() != true) return;
            path = dlg.FileName;
        }

        try
        {
            GpxWriter.Save(_doc, path);
            if (path != File.FilePath)
            {
                File = new GpxFile { FilePath = path, FileName = System.IO.Path.GetFileName(path) };
                FilePathChanged?.Invoke();
            }
            _gpxText = null;
            IsDirty  = false;
            OnPropertyChanged(nameof(GpxText));
            OnPropertyChanged(nameof(HasStrippableTags));
            // La version simplifiée devient le nouvel état de référence
            _simplifyCache.Clear();
            _suppressSimplify = true;
            IsSimplified = false;
            _suppressSimplify = false;
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Erreur lors de l'enregistrement :\n{ex.Message}",
                "Erreur", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    [ObservableProperty]
    private TrackViewModel? _selectedTrack;

    private static readonly double[] SimplifySteps = [1.0, 3.0, 10.0, 20.0];

    [ObservableProperty]
    private int _simplifyStep = 1; // défaut = 3 m

    [ObservableProperty]
    private double _simplifyEpsilon = 3.0;

    partial void OnSimplifyStepChanged(int value)
    {
        SimplifyEpsilon = SimplifySteps[Math.Clamp(value, 0, SimplifySteps.Length - 1)];
    }

    [ObservableProperty]
    private bool _isSimplified = false;

    // État d'avant simplification : les points, et les <trkseg> complets (fréquence cardiaque, cadence…).
    // Le n-ième point correspond au n-ième <trkpt>. Tout ce qui retire des données du fichier (Gommer,
    // Épurer) doit aussi les retirer d'ici, sinon elles reviennent en décochant Simplifier.
    private sealed record SimplifyOriginal(List<TrackPoint> Points, List<XElement> Segments);
    private readonly Dictionary<Track, SimplifyOriginal> _simplifyCache = new();
    private bool _suppressSimplify;

    partial void OnIsSimplifiedChanged(bool value)
    {
        if (_suppressSimplify) return;
        if (value)
        {
            ApplySimplify();
        }
        else
        {
            foreach (var vm in Tracks)
            {
                if (_simplifyCache.TryGetValue(vm.Track, out var original))
                    ReplacePoints(vm, original.Points, original.Segments);
            }
            _simplifyCache.Clear();
            RefreshTrackLayers();
            MarkDirty();
        }
    }

    partial void OnSimplifyEpsilonChanged(double value)
    {
        if (IsSimplified) ApplySimplify();
    }

    private void ApplySimplify()
    {
        var ns = _doc.Root!.Name.Namespace;
        foreach (var vm in Tracks)
        {
            var original = _simplifyCache[vm.Track] = Original(vm);

            // Segment par segment, pour garder les coupures (pauses) de la trace
            var points   = new List<TrackPoint>();
            var segments = new List<XElement>();
            int start = 0;
            foreach (var seg in original.Segments)
            {
                var trkpts    = seg.Elements(ns + "trkpt").ToList();
                var segPoints = original.Points.GetRange(start, trkpts.Count);
                start += trkpts.Count;

                var keep    = RdpKeep(segPoints, SimplifyEpsilon);
                var dropped = trkpts.Where((_, i) => !keep[i]).ToHashSet<XNode>();
                points.AddRange(segPoints.Where((_, i) => keep[i]));
                segments.Add(SegmentWithout(seg, dropped));
            }
            ReplacePoints(vm, points, segments);
        }
        RefreshTrackLayers();
        MarkDirty();
    }

    // État d'avant simplification d'une trace ; son état actuel si elle n'a pas encore été simplifiée
    private SimplifyOriginal Original(TrackViewModel vm)
    {
        if (_simplifyCache.TryGetValue(vm.Track, out var original)) return original;
        var trk = TrkElement(vm);
        return new SimplifyOriginal(vm.Track.Points.ToList(),
            trk.Elements(trk.Name.Namespace + "trkseg").Select(s => new XElement(s)).ToList());
    }

    private static XElement SegmentWithout(XElement seg, HashSet<XNode> dropped) =>
        new(seg.Name, seg.Attributes(), seg.Nodes().Where(n => !dropped.Contains(n)));

    // Les <trk> du document, dans l'ordre de Tracks
    public IEnumerable<XElement> TrkElements => _doc.Root!.Elements(_doc.Root.Name.Namespace + "trk");

    private XElement TrkElement(TrackViewModel vm) => TrkElements.ElementAt(Tracks.IndexOf(vm));

    private void ReplacePoints(TrackViewModel vm, List<TrackPoint> points, List<XElement> segments)
    {
        var trk = TrkElement(vm);
        trk.Elements(trk.Name.Namespace + "trkseg").Remove();
        trk.Add(segments);

        _coordsCache.Remove(vm.Track);
        vm.Track.Points.Clear();
        vm.Track.Points.AddRange(points);
        vm.Track.SegmentSizes = GpxParser.SegmentSizes(segments);
        vm.Refresh();
    }

    [ObservableProperty]
    private bool _isEraserMode;

    partial void OnIsEraserModeChanged(bool value) { if (value) IsSplitMode = false; }

    [ObservableProperty]
    private bool _isSplitMode;

    partial void OnIsSplitModeChanged(bool value) { if (value) IsEraserMode = false; }

    [ObservableProperty]
    private bool _isPeloteMode;

    partial void OnIsPeloteModeChanged(bool value) => RefreshPeloteLayer();

    private ILayer? _peloteLayer;
    private ILayer? _peloteSegmentLayer;

    private static double TurnAngle(IList<TrackPoint> pts, int a, int b, int c)
    {
        double dx1 = pts[b].Longitude - pts[a].Longitude, dy1 = pts[b].Latitude - pts[a].Latitude;
        double dx2 = pts[c].Longitude - pts[b].Longitude, dy2 = pts[c].Latitude - pts[b].Latitude;
        double len = Math.Sqrt((dx1*dx1 + dy1*dy1) * (dx2*dx2 + dy2*dy2));
        if (len < 1e-15) return 0;
        return Math.Acos(Math.Clamp((dx1*dx2 + dy1*dy2) / len, -1.0, 1.0));
    }

    private static double DistM(double lat1, double lon1, double lat2, double lon2)
    {
        double dLat = (lat2 - lat1) * Math.PI / 180;
        double dLon = (lon2 - lon1) * Math.PI / 180;
        double mlat = (lat1 + lat2) / 2 * Math.PI / 180;
        double dx   = dLon * Math.Cos(mlat) * 6371000;
        double dy   = dLat * 6371000;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    private List<(TrackViewModel track, int iStart, int iEnd, double cX, double cY, double radiusWorld, int count)> DetectPelotes()
    {
        const double maxSpreadM = 60;
        const double minPathM   = 80;
        const int    minCount   = 8;

        var result = new List<(TrackViewModel, int, int, double, double, double, int)>();

        foreach (var trackVm in Tracks)
        {
            var pts = trackVm.Track.Points;
            int i = 0;
            while (i < pts.Count)
            {
                double minLat = pts[i].Latitude,  maxLat = pts[i].Latitude;
                double minLon = pts[i].Longitude, maxLon = pts[i].Longitude;
                int j = i + 1;

                while (j < pts.Count)
                {
                    double nMinLat = Math.Min(minLat, pts[j].Latitude);
                    double nMaxLat = Math.Max(maxLat, pts[j].Latitude);
                    double nMinLon = Math.Min(minLon, pts[j].Longitude);
                    double nMaxLon = Math.Max(maxLon, pts[j].Longitude);
                    if (DistM(nMinLat, nMinLon, nMaxLat, nMaxLon) > maxSpreadM) break;
                    minLat = nMinLat; maxLat = nMaxLat;
                    minLon = nMinLon; maxLon = nMaxLon;
                    j++;
                }

                int count = j - i;
                if (count >= minCount)
                {
                    double path = 0;
                    for (int k = i + 1; k < j; k++)
                        path += DistM(pts[k-1].Latitude, pts[k-1].Longitude,
                                      pts[k].Latitude,   pts[k].Longitude);

                    if (path >= minPathM)
                    {
                        // Rogner les extrémités rectilignes : avancer iCore tant que l'angle
                        // de changement de direction est inférieur au seuil (segment d'approche droit)
                        const double minTurnRad = Math.PI / 6; // 30°
                        int iCore = i, jCore = j;

                        while (iCore + 2 < jCore && jCore - iCore > minCount)
                        {
                            if (TurnAngle(pts, iCore, iCore + 1, iCore + 2) >= minTurnRad) break;
                            iCore++;
                        }
                        while (jCore - 3 >= iCore && jCore - iCore > minCount)
                        {
                            if (TurnAngle(pts, jCore - 3, jCore - 2, jCore - 1) >= minTurnRad) break;
                            jCore--;
                        }

                        // Centroïde = centre de la boîte englobante du noyau [iCore, jCore)
                        double cMinLat = pts[iCore].Latitude,  cMaxLat = pts[iCore].Latitude;
                        double cMinLon = pts[iCore].Longitude, cMaxLon = pts[iCore].Longitude;
                        for (int k = iCore + 1; k < jCore; k++)
                        {
                            cMinLat = Math.Min(cMinLat, pts[k].Latitude);
                            cMaxLat = Math.Max(cMaxLat, pts[k].Latitude);
                            cMinLon = Math.Min(cMinLon, pts[k].Longitude);
                            cMaxLon = Math.Max(cMaxLon, pts[k].Longitude);
                        }
                        var (xSW, ySW) = SphericalMercator.FromLonLat(cMinLon, cMinLat);
                        var (xNE, yNE) = SphericalMercator.FromLonLat(cMaxLon, cMaxLat);
                        double cX = (xSW + xNE) / 2, cY = (ySW + yNE) / 2;

                        double maxR = 0;
                        for (int k = iCore; k < jCore; k++)
                        {
                            var (wx, wy) = SphericalMercator.FromLonLat(pts[k].Longitude, pts[k].Latitude);
                            double ddx = wx - cX, ddy = wy - cY;
                            maxR = Math.Max(maxR, Math.Sqrt(ddx * ddx + ddy * ddy));
                        }

                        result.Add((trackVm, iCore, jCore, cX, cY, Math.Max(maxR * 1.3, 20), jCore - iCore));
                        i = j;
                        continue;
                    }
                }
                i++;
            }
        }

        return result;
    }

    private void RefreshPeloteLayer()
    {
        if (_peloteSegmentLayer != null) { Map.Layers.Remove(_peloteSegmentLayer); _peloteSegmentLayer = null; }
        if (_peloteLayer        != null) { Map.Layers.Remove(_peloteLayer);        _peloteLayer        = null; }
        if (!IsPeloteMode) return;

        var pelotes = DetectPelotes();
        if (pelotes.Count == 0) return;

        // Layer 1 : segments de la pelote surlignés en orange
        var segFeatures = pelotes
            .SelectMany(p => CoordsBetween(p.track.Track, p.iStart, p.iEnd))
            .Select(coords => (IFeature)new GeometryFeature(new LineString(coords)))
            .ToList();

        _peloteSegmentLayer = new MemoryLayer
        {
            Name     = "PeloteSegments",
            Features = segFeatures,
            Style    = new VectorStyle { Line = new Pen(Color.Orange, 4) }
        };
        Map.Layers.Add(_peloteSegmentLayer);

        // Layer 2 : cercle centré sur la pelote
        var features = pelotes.Select(p =>
            (IFeature)new PointFeature(new MPoint(p.cX, p.cY))
        ).ToList();

        _peloteLayer = new MemoryLayer
        {
            Name     = "Pelotes",
            Features = features,
            Style    = new ImageStyle
            {
                Image       = "embedded://GpxManager.Assets.pelote.svg",
                SymbolScale = 1.0
            }
        };
        Map.Layers.Add(_peloteLayer);
    }

    public void SplitTrack(TrackViewModel trackVm, int splitIndex)
    {
        var points = trackVm.Track.Points;
        if (splitIndex <= 0 || splitIndex >= points.Count - 1) return;

        var trk = TrkElement(trackVm);
        var (before, after) = SplitSegments(trk.Elements(trk.Name.Namespace + "trkseg"), splitIndex);

        var baseName = trackVm.Name;
        var track1 = new Track { Name = $"{baseName} (1)", Points = points.Take(splitIndex + 1).ToList(),
                                 SegmentSizes = GpxParser.SegmentSizes(before) };
        var track2 = new Track { Name = $"{baseName} (2)", Points = points.Skip(splitIndex).ToList(),
                                 SegmentSizes = GpxParser.SegmentSizes(after) };

        // XML
        trk.AddAfterSelf(CopyTrk(trk, track1.Name, before), CopyTrk(trk, track2.Name, after));
        trk.Remove();

        // Trace simplifiée : couper aussi l'original au même point, pour que décocher rende tout son détail
        if (_simplifyCache.Remove(trackVm.Track, out var original))
        {
            int i = original.Points.IndexOf(points[splitIndex]);
            var (segs1, segs2) = SplitSegments(original.Segments, i);
            _simplifyCache[track1] = new SimplifyOriginal(original.Points.Take(i + 1).ToList(), segs1);
            _simplifyCache[track2] = new SimplifyOriginal(original.Points.Skip(i).ToList(), segs2);
        }

        // ViewModel
        int insertIdx = Tracks.IndexOf(trackVm);
        Tracks.Remove(trackVm);
        Tracks.Insert(insertIdx,     new TrackViewModel(track1, insertIdx + 1));
        Tracks.Insert(insertIdx + 1, new TrackViewModel(track2, insertIdx + 2));
        for (int i = 0; i < Tracks.Count; i++) Tracks[i].Number = i + 1;

        IsSplitMode = false;
        MarkDirty();
        RefreshTrackLayers();
    }

    // Copies des <trkseg>, coupées au n-ième point de la trace, qui est gardé des deux côtés
    private static (List<XElement> before, List<XElement> after) SplitSegments(IEnumerable<XElement> segments, int index)
    {
        List<XElement> before = [], after = [];
        foreach (var seg in segments)
        {
            var trkpts = seg.Elements(seg.Name.Namespace + "trkpt").ToList();
            if (index < 0)                  after.Add(new XElement(seg));
            else if (index >= trkpts.Count) before.Add(new XElement(seg));
            else
            {
                before.Add(SegmentWithout(seg, trkpts.Skip(index + 1).ToHashSet<XNode>()));
                after.Add(SegmentWithout(seg, trkpts.Take(index).ToHashSet<XNode>()));
            }
            index -= trkpts.Count;
        }
        return (before, after);
    }

    // Même <trk> (type, description…) avec un autre nom et d'autres segments
    private static XElement CopyTrk(XElement trk, string name, List<XElement> segments)
    {
        var ns = trk.Name.Namespace;
        return new XElement(trk.Name, trk.Attributes(),
            new XElement(ns + "name", name),
            trk.Elements().Where(e => e.Name != ns + "name" && e.Name != ns + "trkseg"),
            segments);
    }

    public void EraseZone(MRect worldRect)
    {
        var (minLon, minLat) = SphericalMercator.ToLonLat(worldRect.MinX, worldRect.MinY);
        var (maxLon, maxLat) = SphericalMercator.ToLonLat(worldRect.MaxX, worldRect.MaxY);

        bool InZone(double lat, double lon) =>
            lat >= minLat && lat <= maxLat && lon >= minLon && lon <= maxLon;

        bool InZoneEl(XElement e)
        {
            if (!double.TryParse(e.Attribute("lat")?.Value, System.Globalization.NumberStyles.Any,
                    System.Globalization.CultureInfo.InvariantCulture, out var lat)) return false;
            if (!double.TryParse(e.Attribute("lon")?.Value, System.Globalization.NumberStyles.Any,
                    System.Globalization.CultureInfo.InvariantCulture, out var lon)) return false;
            return InZone(lat, lon);
        }

        var ns = _doc.Root!.Name.Namespace;

        // Avant le test « rien à effacer » : la zone peut ne contenir que des points masqués par Simplifier
        int hidden = 0;
        foreach (var original in _simplifyCache.Values)
        {
            hidden += original.Points.RemoveAll(p => InZone(p.Latitude, p.Longitude));
            original.Segments.Descendants().Where(InZoneEl).Remove();
        }

        // Tout ce qui porte lat/lon : traces, waypoints, mais aussi itinéraires (<rtept>, et les points
        // intermédiaires que Garmin met dans leurs extensions), que la carte n'affiche pas
        var toRemove = _doc.Descendants().Where(InZoneEl).ToList();
        if (toRemove.Count == 0 && hidden == 0) return;
        toRemove.ForEach(e => e.Remove());

        // Le cadre (facultatif) donne les coordonnées extrêmes : il peut trahir un point gommé
        _doc.Descendants(ns + "bounds").Remove();

        foreach (var trackVm in Tracks)
        {
            int before = trackVm.Track.Points.Count;
            trackVm.Track.Points.RemoveAll(p => InZone(p.Latitude, p.Longitude));
            if (trackVm.Track.Points.Count != before)
            {
                var trk = TrkElement(trackVm);
                trackVm.Track.SegmentSizes = GpxParser.SegmentSizes(trk.Elements(trk.Name.Namespace + "trkseg"));
                _coordsCache.Remove(trackVm.Track);
                trackVm.Refresh();
            }
        }

        var removedWpts = Waypoints.Where(w => InZone(w.Latitude, w.Longitude)).ToList();
        if (removedWpts.Count > 0)
        {
            removedWpts.ForEach(w => Waypoints.Remove(w));
            RefreshWaypointLayer();
        }

        MarkDirty();
        RefreshTrackLayers();
    }

    private void RefreshWaypointLayer()
    {
        if (_waypointLayer != null)
        {
            Map.Layers.Remove(_waypointLayer);
            _waypointLayer = null;
        }
        WaypointPositions = [];
        BuildWaypointLayer(Map);
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMapMode))]
    [NotifyPropertyChangedFor(nameof(IsSatelliteMode))]
    [NotifyPropertyChangedFor(nameof(IsTopoMode))]
    private MapSource _selectedMapSource = MapSource.Map;

    public bool IsMapMode
    {
        get => SelectedMapSource == MapSource.Map;
        set { if (value) SelectedMapSource = MapSource.Map; }
    }

    public bool IsSatelliteMode
    {
        get => SelectedMapSource == MapSource.Satellite;
        set { if (value) SelectedMapSource = MapSource.Satellite; }
    }

    public bool IsTopoMode
    {
        get => SelectedMapSource == MapSource.Topo;
        set { if (value) SelectedMapSource = MapSource.Topo; }
    }

    public ObservableCollection<TrackViewModel> Tracks { get; } = [];
    public ObservableCollection<Waypoint> Waypoints { get; } = [];

    public Action? CloseRequested { get; set; }
    public Action? FilePathChanged { get; set; }

    private string? _gpxText;
    public string GpxText => _gpxText ??= LoadGpxText();

    private string LoadGpxText()
    {
        using var sw = new System.IO.StringWriter();
        _doc.Save(sw);
        return sw.ToString();
    }

    public HashSet<TrackViewModel> SelectedTracks { get; } = [];
    public event Action<IReadOnlyList<TrackViewModel>, TrackViewModel?>? SelectionUpdated;

    private ILayer _bgLayer = null!;
    private ILayer? _waypointLayer;
    private readonly List<ILayer> _trackLineLayers = [];
    private readonly List<ILayer> _arrowLayers     = [];
    private readonly Dictionary<ILayer, TrackViewModel> _layerToTrack  = [];
    private readonly Dictionary<Track, Coordinate[][]>  _coordsCache   = [];
    private double _arrowSpacingWorld = 5000;  // mis à jour par SetArrowSpacing

    public ILayer? WaypointLayer => _waypointLayer;
    public IReadOnlyList<(MPoint WorldPos, Waypoint Waypoint)> WaypointPositions { get; private set; } = [];

    public GpxFileViewModel(GpxFile file, XDocument doc, bool isDirty = false)
    {
        File     = file;
        _doc     = doc;
        _isDirty = isDirty;
        foreach (var (track, i) in file.Tracks.Select((t, i) => (t, i)))
            Tracks.Add(new TrackViewModel(track, i + 1));
        foreach (var wp in file.Waypoints)
            Waypoints.Add(wp);

        Map = BuildMap();
    }

    // Constantes exposées pour la détection de survol dans MapView
    public const double WptSvgWidth  = 24.0;
    public const double WptSvgHeight = 36.0;
    public const double WptScale     = 0.7;
    public const double WptOffsetY   = WptSvgHeight / 2;   // 18 px, convention Y-up Mapsui

    private static readonly string PinUri =
        "embedded://GpxManager.Assets.pin.svg";
    private static readonly string ParkingPinUri =
        "embedded://GpxManager.Assets.parking.svg";
    private static readonly string PhotoPinUri =
        "embedded://GpxManager.Assets.photo.svg";

    private static readonly string FinishPinUri =
        "embedded://GpxManager.Assets.finish.svg";

    private static string PinFor(Waypoint wp) =>
        wp.IsParking ? ParkingPinUri
        : wp.IsFinish ? FinishPinUri
        : wp.IsPhoto  ? PhotoPinUri
        : PinUri;

    private void BuildWaypointLayer(Mapsui.Map map)
    {
        if (Waypoints.Count == 0) return;

        var positions = new List<(MPoint, Waypoint)>();
        var features  = new List<IFeature>();

        foreach (var wp in Waypoints)
        {
            var (x, y) = SphericalMercator.FromLonLat(wp.Longitude, wp.Latitude);
            positions.Add((new MPoint(x, y), wp));
            var f = new GeometryFeature(new NetTopologySuite.Geometries.Point(
                new NetTopologySuite.Geometries.Coordinate(x, y)));
            f.Styles.Add(new ImageStyle
            {
                Image       = PinFor(wp),
                SymbolScale = WptScale,
                Offset      = new Offset(0, WptOffsetY)  // Y-up : centre au-dessus, pointe sur le point géo
            });
            features.Add(f);
        }

        WaypointPositions = positions;
        _waypointLayer = new MemoryLayer
        {
            Name     = "Waypoints",
            Features = features,
            Style    = null   // style porté par chaque feature (épingle standard, parking, arrivée ou photo)
        };
        map.Layers.Add(_waypointLayer);
    }

    partial void OnSelectedMapSourceChanged(MapSource value) => SwapBackgroundLayer();

    private MRect? ComputeExtent()
    {
        var pts = Tracks.SelectMany(t => t.Track.Points).Select(p => (p.Longitude, p.Latitude)).ToList();
        if (pts.Count == 0) pts = Waypoints.Select(w => (w.Longitude, w.Latitude)).ToList();
        if (pts.Count == 0) return null;
        var (minX, minY) = SphericalMercator.FromLonLat(pts.Min(p => p.Longitude), pts.Min(p => p.Latitude));
        var (maxX, maxY) = SphericalMercator.FromLonLat(pts.Max(p => p.Longitude), pts.Max(p => p.Latitude));
        var raw = new MRect(minX, minY, maxX, maxY);
        return raw.Grow(Math.Max(raw.Width, raw.Height) * 0.15 + 500);
    }

    private static readonly Mapsui.Styles.Color ColorRed  = new(210, 0, 0);
    private static readonly Mapsui.Styles.Color ColorBlue = new(30, 100, 220);

    private Mapsui.Map BuildMap()
    {
        var map = new Mapsui.Map();
        _bgLayer = OpenStreetMap.CreateTileLayer("GpxManager");
        map.Layers.Add(_bgLayer);

        // Étend le zoom jusqu'au niveau 22 (OSM natif = 19) pour édition précise
        const double res0 = 156543.0337;
        map.Navigator.OverrideResolutions = Enumerable.Range(0, 23)
            .Select(z => res0 / Math.Pow(2, z))
            .OrderByDescending(r => r)
            .ToList();

        RefreshTrackLayers(map);
        BuildWaypointLayer(map);
        return map;
    }

    // Appelé sur changement de sélection
    private void RefreshTrackLayers(Mapsui.Map? target = null)
    {
        var map = target ?? Map;

        // Supprime lignes ET flèches
        foreach (var l in _trackLineLayers) map.Layers.Remove(l);
        foreach (var l in _arrowLayers)     map.Layers.Remove(l);
        _trackLineLayers.Clear();
        _arrowLayers.Clear();
        _layerToTrack.Clear();

        void AddTrack(TrackViewModel trackVm, bool selected)
        {
            if (trackVm.Track.Points.Count < 2) return;
            var lineLayer = BuildLineLayer(trackVm.Track, selected);
            map.Layers.Add(lineLayer);
            _trackLineLayers.Add(lineLayer);
            _layerToTrack[lineLayer] = trackVm;
        }

        foreach (var t in Tracks.Where(t => !SelectedTracks.Contains(t))) AddTrack(t, false);
        foreach (var t in SelectedTracks)                                  AddTrack(t, true);

        if (IsPeloteMode) RefreshPeloteLayer();
        RefreshArrowLayers(map);
    }

    // Appelé sur changement de zoom/taille de la carte
    public void SetArrowSpacing(double viewportWidthPx, double resolution)
    {
        _arrowSpacingWorld = viewportWidthPx / 4.0 * resolution;
        RefreshArrowLayers(Map);
    }

    private void RefreshArrowLayers(Mapsui.Map map)
    {
        foreach (var l in _arrowLayers) map.Layers.Remove(l);
        _arrowLayers.Clear();

        void AddArrows(TrackViewModel trackVm, bool selected)
        {
            if (trackVm.Track.Points.Count < 2) return;
            var layer = BuildArrowLayer(GetCoords(trackVm.Track), selected ? ColorBlue : ColorRed);
            map.Layers.Add(layer);
            _arrowLayers.Add(layer);
        }

        foreach (var t in Tracks.Where(t => !SelectedTracks.Contains(t))) AddArrows(t, false);
        foreach (var t in SelectedTracks)                                  AddArrows(t, true);

        // Waypoints toujours au-dessus
        if (_waypointLayer != null)
        {
            map.Layers.Remove(_waypointLayer);
            map.Layers.Add(_waypointLayer);
        }
    }

    // Un tableau par segment : la carte ne relie pas deux segments (GPS arrêté, puis repris plus loin)
    private Coordinate[][] GetCoords(Track track)
    {
        if (!_coordsCache.TryGetValue(track, out var c))
        {
            c = new Coordinate[track.SegmentSizes.Length][];
            int start = 0;
            for (int s = 0; s < c.Length; s++)
            {
                c[s] = track.Points.GetRange(start, track.SegmentSizes[s])
                    .Select(p => SphericalMercator.FromLonLat(p.Longitude, p.Latitude))
                    .Select(pt => new Coordinate(pt.x, pt.y))
                    .ToArray();
                start += c[s].Length;
            }
            _coordsCache[track] = c;
        }
        return c;
    }

    // Les lignes à tracer pour les points [from, to[ de la trace, une par segment
    private IEnumerable<Coordinate[]> CoordsBetween(Track track, int from, int to)
    {
        int start = 0;
        foreach (var seg in GetCoords(track))
        {
            int a = Math.Max(from - start, 0), b = Math.Min(to - start, seg.Length);
            if (b - a >= 2) yield return seg[a..b];
            start += seg.Length;
        }
    }

    public void MoveTrack(TrackViewModel track, int newIndex)
    {
        int old = Tracks.IndexOf(track);
        int target = old < newIndex ? newIndex - 1 : newIndex;
        if (old < 0 || target == old) return;

        // Déplacer le <trk> parmi les autres, sans passer après l'éventuel <extensions> du fichier
        var trk = TrkElement(track);
        trk.Remove();
        if (target == 0) TrkElements.First().AddBeforeSelf(trk);
        else             TrkElements.ElementAt(target - 1).AddAfterSelf(trk);

        Tracks.Move(old, target);
        for (int i = 0; i < Tracks.Count; i++) Tracks[i].Number = i + 1;
        MarkDirty();
        RefreshTrackLayers();
    }

    public void SetSelection(IList<TrackViewModel> all, TrackViewModel? primary)
    {
        SelectedTracks.Clear();
        foreach (var t in all) SelectedTracks.Add(t);
        SelectedTrack = primary;
        SelectionUpdated?.Invoke([.. SelectedTracks], primary);
        RefreshTrackLayers();
        JoinTracksCommand.NotifyCanExecuteChanged();
    }

    private bool CanJoinTracks() => SelectedTracks.Count == 2;

    [RelayCommand(CanExecute = nameof(CanJoinTracks))]
    private void JoinTracks()
    {
        var ordered  = SelectedTracks.OrderBy(t => Tracks.IndexOf(t)).ToList();
        var firstVm  = ordered[0];
        var secondVm = ordered[1];
        int firstIdx  = Tracks.IndexOf(firstVm);
        int secondIdx = Tracks.IndexOf(secondVm);

        var mergedName = $"{firstVm.Name} + {secondVm.Name}";
        var (first, second) = (Original(firstVm), Original(secondVm));

        try
        {
            var ns      = _doc.Root!.Name.Namespace;
            var trkList = _doc.Root.Elements(ns + "trk").ToList();

            var allSegs = trkList[firstIdx].Elements(ns + "trkseg")
                          .Concat(trkList[secondIdx].Elements(ns + "trkseg"))
                          .Select(s => new XElement(s))
                          .ToList();

            trkList[firstIdx].ReplaceWith(CopyTrk(trkList[firstIdx], mergedName, allSegs));
            trkList[secondIdx].Remove();
            MarkDirty();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Erreur lors de la jointure :\n{ex.Message}",
                "Erreur", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        // Mise à jour du ViewModel
        _coordsCache.Remove(firstVm.Track);
        _coordsCache.Remove(secondVm.Track);

        var mergedPoints = firstVm.Track.Points.Concat(secondVm.Track.Points).ToList();
        var mergedTrack  = new Track { Name = mergedName, Points = mergedPoints,
                                       SegmentSizes = [.. firstVm.Track.SegmentSizes, .. secondVm.Track.SegmentSizes] };

        // Trace simplifiée : joindre aussi les originaux, pour que décocher rende tout son détail
        if (IsSimplified)
        {
            _simplifyCache.Remove(firstVm.Track);
            _simplifyCache.Remove(secondVm.Track);
            _simplifyCache[mergedTrack] = new SimplifyOriginal(
                [.. first.Points, .. second.Points], [.. first.Segments, .. second.Segments]);
        }

        Tracks.Remove(firstVm);
        Tracks.Remove(secondVm);
        Tracks.Insert(firstIdx, new TrackViewModel(mergedTrack, firstIdx + 1));
        for (int i = 0; i < Tracks.Count; i++) Tracks[i].Number = i + 1;

        SetSelection([], null);
    }

    // keep[i] : le point i est conservé (toujours le cas du premier et du dernier)
    private static bool[] RdpKeep(IList<TrackPoint> pts, double epsilonM)
    {
        var keep = new bool[pts.Count];
        if (pts.Count == 0) return keep;
        keep[0] = keep[^1] = true;
        RdpRecurse(pts, 0, pts.Count - 1, epsilonM, keep);
        return keep;
    }

    private static void RdpRecurse(IList<TrackPoint> pts, int lo, int hi, double epsilonM, bool[] keep)
    {
        if (hi - lo < 2) return;
        double maxD = 0; int maxI = lo;
        for (int i = lo + 1; i < hi; i++)
        {
            double d = SegDistM(pts[i], pts[lo], pts[hi]);
            if (d > maxD) { maxD = d; maxI = i; }
        }
        if (maxD > epsilonM)
        {
            keep[maxI] = true;
            RdpRecurse(pts, lo, maxI, epsilonM, keep);
            RdpRecurse(pts, maxI, hi, epsilonM, keep);
        }
    }

    private static double SegDistM(TrackPoint p, TrackPoint a, TrackPoint b)
    {
        const double R = 6371000.0;
        double cosLat = Math.Cos(a.Latitude * Math.PI / 180.0);
        double mDeg   = R * Math.PI / 180.0;
        double bx = (b.Longitude - a.Longitude) * cosLat * mDeg;
        double by = (b.Latitude  - a.Latitude)  * mDeg;
        double px = (p.Longitude - a.Longitude) * cosLat * mDeg;
        double py = (p.Latitude  - a.Latitude)  * mDeg;
        double len2 = bx * bx + by * by;
        if (len2 < 1e-10) return Math.Sqrt(px * px + py * py);
        double t  = Math.Clamp((px * bx + py * by) / len2, 0, 1);
        double dx = px - t * bx, dy = py - t * by;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    public TrackViewModel? FindTrackByLayer(ILayer layer)
        => _layerToTrack.TryGetValue(layer, out var vm) ? vm : null;

    private MemoryLayer BuildLineLayer(Track track, bool selected)
    {
        var color = selected ? ColorBlue : ColorRed;
        var features = new List<IFeature>();
        foreach (var coords in GetCoords(track).Where(c => c.Length > 0))
        {
            // Segment d'un seul point : pas de ligne possible, un rond le garde visible et cliquable
            bool alone = coords.Length == 1;
            var feature = new GeometryFeature(alone
                ? new NetTopologySuite.Geometries.Point(coords[0])
                : new LineString(coords));
            feature.Styles.Add(alone
                ? new SymbolStyle { Fill = new Brush(color), Line = null, Outline = null, SymbolType = SymbolType.Ellipse, SymbolScale = 0.25 }
                : new VectorStyle { Line = new Pen(color, selected ? 4 : 3), Fill = null });
            features.Add(feature);
        }
        return new MemoryLayer { Name = track.Name, Features = features, Style = null };
    }

    private MemoryLayer BuildArrowLayer(Coordinate[][] segments, Mapsui.Styles.Color color)
    {
        var features = BuildArrowFeatures(segments, color, _arrowSpacingWorld).ToList();
        return new MemoryLayer { Name = "Arrows", Features = features, Style = null };
    }

    private static IEnumerable<IFeature> BuildArrowFeatures(
        Coordinate[][] segments, Mapsui.Styles.Color color, double spacingWorld)
    {
        // Les pas d'un point au suivant, à l'intérieur des segments seulement
        var steps = segments
            .SelectMany(s => s.Zip(s.Skip(1), (a, b) => (a, b, len: a.Distance(b))))
            .ToList();
        double totalLen = steps.Sum(s => s.len);
        if (totalLen < 10) yield break;

        // Nombre de flèches : au moins 1, espacées de ~spacingWorld
        int count = Math.Max(1, (int)Math.Floor(totalLen / spacingWorld));

        // Si 1 seule flèche : mi-parcours ; sinon répartition uniforme
        double[] targets = count == 1
            ? [totalLen / 2.0]
            : Enumerable.Range(1, count).Select(k => k * totalLen / (count + 1)).ToArray();

        double traveled = 0;
        int ti = 0;
        foreach (var (a, b, len) in steps)
        {
            while (ti < targets.Length && traveled + len >= targets[ti])
            {
                double t     = (targets[ti] - traveled) / len;
                double cx    = a.X + t * (b.X - a.X);
                double cy    = a.Y + t * (b.Y - a.Y);
                double theta = Math.Atan2(b.X - a.X, b.Y - a.Y);

                var f = new GeometryFeature(
                    new NetTopologySuite.Geometries.Point(new Coordinate(cx, cy)));
                f.Styles.Add(new SymbolStyle
                {
                    Fill           = new Brush(color),
                    Line           = null,
                    SymbolType     = SymbolType.Triangle,
                    SymbolScale    = 0.44,
                    SymbolRotation = theta * 180 / Math.PI
                });
                yield return f;
                ti++;
            }
            traveled += len;
        }
    }

    private void SwapBackgroundLayer()
    {
        Map.Layers.Remove(_bgLayer);
        _bgLayer = SelectedMapSource switch
        {
            MapSource.Satellite => new TileLayer(new HttpTileSource(
                new GlobalSphericalMercator(),
                "https://server.arcgisonline.com/ArcGIS/rest/services/World_Imagery/MapServer/tile/{z}/{y}/{x}")),
            MapSource.Topo => new TileLayer(new HttpTileSource(
                new GlobalSphericalMercator(),
                "https://services.arcgisonline.com/ArcGIS/rest/services/World_Topo_Map/MapServer/tile/{z}/{y}/{x}")),
            _ => OpenStreetMap.CreateTileLayer("GpxManager")
        };
        Map.Layers.Insert(0, _bgLayer);
    }

    private static readonly HashSet<string> TagsToStrip =
        ["extensions", "geotracker", "metadata"];

    public bool HasStrippableTags => TagsToStrip.Any(tag =>
        GpxText.Contains($"<{tag}", StringComparison.OrdinalIgnoreCase));

    [RelayCommand]
    private void Epurer()
    {
        var confirm = MessageBox.Show(
            $"Supprimer les balises suivantes de :\n{File.FileName}\n\n"
            + string.Join("\n", TagsToStrip.Select(t => $"  • <{t}>")),
            "Épurer le GPX",
            MessageBoxButton.OKCancel,
            MessageBoxImage.Question);

        if (confirm != MessageBoxResult.OK) return;

        try
        {
            _doc.Descendants()
                .Concat(_simplifyCache.Values.SelectMany(o => o.Segments.Descendants()))
                .Where(e => TagsToStrip.Contains(e.Name.LocalName))
                .ToList()
                .ForEach(e => e.Remove());

            _doc.Root!.Attributes()
                .Where(a => a.Name.LocalName != "version")
                .ToList()
                .ForEach(a => a.Remove());
            _doc.Root.SetAttributeValue("creator", "GpxManager");   // obligatoire dans un GPX

            MarkDirty();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Erreur lors de l'épuration :\n{ex.Message}",
                "Erreur", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    [RelayCommand]
    private void RenameTrack(TrackViewModel trackVm)
    {
        var dialog = new Window
        {
            Title = "Renommer la trace",
            Width = 360, Height = 140,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = Application.Current.MainWindow,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false
        };
        var sp = new StackPanel { Margin = new Thickness(16) };
        var tb = new TextBox { Text = trackVm.Name };
        var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
        var ok     = new Button { Content = "OK",      Width = 75, IsDefault = true, Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = "Annuler", Width = 75, IsCancel = true };
        ok.Click += (_, _) => dialog.DialogResult = true;
        btns.Children.Add(ok);
        btns.Children.Add(cancel);
        sp.Children.Add(new TextBlock { Text = "Nom de la trace :", Margin = new Thickness(0, 0, 0, 6) });
        sp.Children.Add(tb);
        sp.Children.Add(btns);
        dialog.Content = sp;
        dialog.Loaded += (_, _) => { tb.Focus(); tb.SelectAll(); };

        if (dialog.ShowDialog() != true) return;
        var newName = tb.Text.Trim();
        if (string.IsNullOrEmpty(newName) || newName == trackVm.Name) return;

        try
        {
            var ns = _doc.Root!.Name.Namespace;
            var trkList = _doc.Root.Elements(ns + "trk").ToList();
            var idx = trackVm.Number - 1;
            if (idx >= 0 && idx < trkList.Count)
            {
                var nameEl = trkList[idx].Element(ns + "name");
                if (nameEl != null) nameEl.Value = newName;
                else trkList[idx].AddFirst(new XElement(ns + "name", newName));
                MarkDirty();
            }
            trackVm.Name = newName;
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Erreur lors du renommage :\n{ex.Message}", "Erreur", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private static List<XElement> _trackClipboard = [];

    [RelayCommand]
    private void CopyTracks(TrackViewModel trackVm)
    {
        var toCopy = SelectedTracks.Contains(trackVm) && SelectedTracks.Count > 1
            ? Tracks.Where(SelectedTracks.Contains)
            : [trackVm];
        _trackClipboard = toCopy.Select(vm => GpxParser.CopyTrack(TrkElement(vm))).ToList();
        PasteTracksCommand.NotifyCanExecuteChanged();
    }

    private static bool CanPasteTracks() => _trackClipboard.Count > 0;

    [RelayCommand(CanExecute = nameof(CanPasteTracks))]
    private void PasteTracks()
    {
        foreach (var trk in _trackClipboard)
        {
            var added = GpxParser.AddTrack(_doc, trk);
            Tracks.Add(new TrackViewModel(GpxParser.ParseTrack(added), Tracks.Count + 1));
        }

        MarkDirty();
        RefreshTrackLayers();
    }

    [RelayCommand]
    private void DeleteTrack(TrackViewModel trackVm)
    {
        var result = MessageBox.Show(
            $"Supprimer la trace \"{trackVm.Name}\" ?",
            "Supprimer",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No);
        if (result != MessageBoxResult.Yes) return;

        var ns = _doc.Root!.Name.Namespace;
        _doc.Root.Elements(ns + "trk").ToList()[trackVm.Number - 1].Remove();
        _doc.Descendants(ns + "bounds").Remove();   // comme pour Gommer : il peut trahir la trace supprimée

        Tracks.Remove(trackVm);
        for (int i = 0; i < Tracks.Count; i++) Tracks[i].Number = i + 1;

        MarkDirty();
        RefreshTrackLayers();
    }

    [RelayCommand]
    private void Close()
    {
        if (IsDirty)
        {
            var result = System.Windows.MessageBox.Show(
                $"« {File.FileName} » a des modifications non sauvegardées.\n\nFermer quand même ?",
                "Modifications non sauvegardées",
                System.Windows.MessageBoxButton.YesNo,
                System.Windows.MessageBoxImage.Warning,
                System.Windows.MessageBoxResult.No);
            if (result != System.Windows.MessageBoxResult.Yes) return;
        }
        CloseRequested?.Invoke();
    }
}
