namespace ApexTrace.App;

public enum PageKind
{
    Home,
    Realtime,
    MultiLap,
    Replay,
    Compare,
    Coach,
    Setup,
    Library,
    Settings
}

public sealed record NavigationItem(string Title, PageKind Page)
{
    // Single 24-unit grid for the desktop navigation icons.
    public string Outline => Page switch
    {
        PageKind.Home => "M3,11 L12,3 21,11 M5,9 V21 H10 V15 H14 V21 H19 V9",
        PageKind.Realtime => "M2,12 H6 L9,4 14,20 17,12 H22",
        PageKind.MultiLap => "M4,4 V20 H21 M8,15 V10 M13,15 V5 M18,15 V8",
        PageKind.Replay => "M21,12 A9,9 0 1 1 20.99,11.95 M10,8 L16,12 10,16 Z",
        PageKind.Compare => "M3,7 H20 L16,3 M21,17 H4 L8,21 M4,12 H20",
        PageKind.Coach => "M20.5,12 A8.5,8.5 0 1 1 12,3.5 M16,12 A4,4 0 1 1 12,8 M12,12 L21,3 M17,3 H21 V7",
        PageKind.Setup => "M3,6 H8 M12,6 H21 M3,12 H14 M18,12 H21 M3,18 H6 M10,18 H21 M8,4 V8 H12 V4 Z M14,10 V14 H18 V10 Z M6,16 V20 H10 V16 Z",
        PageKind.Library => "M3,8 H21 V20 H3 Z M3,4 H21 V8 H3 Z M9,12 H15",
        _ => "M12,3 L14,5 17,4 20,7 19,10 22,12 19,14 20,17 17,20 14,19 12,21 10,19 7,20 4,17 5,14 2,12 5,10 4,7 7,4 10,5 Z M15,12 A3,3 0 1 1 14.99,11.95"
    };
}
