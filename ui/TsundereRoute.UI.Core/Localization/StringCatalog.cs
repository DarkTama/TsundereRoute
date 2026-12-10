namespace TsundereRoute.UI.Core.Localization;

public static class StringCatalog
{
    public static readonly IReadOnlyDictionary<string, string> English = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["App.Name"] = "TsundereRoute",
        ["App.Description"] = "Automatic network failover and latency monitor for Windows.",

        ["Nav.Dashboard"] = "Dashboard",
        ["Nav.PingTracer"] = "Ping Tracer",
        ["Nav.Settings"] = "Settings",
        ["Nav.About"] = "About",

        ["Banner.BackendNotRunning.Title"] = "Backend is not running",
        ["Banner.BackendNotRunning.Message"] = "TsundereRoute service is not reachable. Start the background service to resume live monitoring.",
        ["Banner.Unauthorized.Title"] = "Authentication failed",
        ["Banner.Unauthorized.Message"] = "The session token was rejected by the backend. Retry to reload credentials.",
        ["Banner.Retry"] = "Retry",

        ["Dashboard.Title"] = "Dashboard",
        ["Dashboard.SummaryHeading"] = "Connection summary",
        ["Dashboard.ActiveLink"] = "Active link",
        ["Dashboard.Mode"] = "Mode",
        ["Dashboard.Latency"] = "Latency",
        ["Dashboard.LinksHeading"] = "Monitored links",
        ["Dashboard.PrimaryLink"] = "Primary",
        ["Dashboard.SecondaryLink"] = "Secondary",
        ["Dashboard.WaitingIdle"] = "Waiting for live status from the backend. Not that I am rushing you or anything.",
        ["Dashboard.NoActiveLink"] = "None",
        ["Dashboard.LatencyUnit"] = "ms",
        ["Dashboard.LatencyUnknown"] = "--",
        ["Dashboard.PendingApproval"] = "Pending confirmation",

        ["Mode.Auto"] = "Automatic",
        ["Mode.ForcePrimary"] = "Force primary",
        ["Mode.ForceSecondary"] = "Force secondary",

        ["State.Healthy"] = "Healthy",
        ["State.Degraded"] = "Degraded",
        ["State.Down"] = "Down",
        ["State.Disconnected"] = "Disconnected",
        ["State.Unknown"] = "Unknown",

        ["Connection.Connecting"] = "Connecting...",
        ["Connection.Connected"] = "Connected",
        ["Connection.BackendNotRunning"] = "Backend not running",
        ["Connection.Unauthorized"] = "Unauthorized",

        ["PingTracer.Title"] = "Ping Tracer",
        ["PingTracer.Placeholder"] = "Multi-host latency charts and target presets will appear here.",

        ["Settings.Title"] = "Settings",
        ["Settings.LanguageLabel"] = "Display language",
        ["Settings.LanguageAuto"] = "System default",
        ["Settings.LanguageEnglish"] = "English",
        ["Settings.LanguageIndonesian"] = "Bahasa Indonesia",
        ["Settings.Placeholder"] = "Adapter, probe, Wi-Fi, and notification settings will appear here.",

        ["About.Title"] = "About",
        ["About.VersionLabel"] = "Version",
        ["About.RuntimeLabel"] = "Runtime",
        ["About.RuntimeValue"] = "WinUI 3 (.NET 10)",

        ["Widget.Title"] = "TsundereRoute Widget",
        ["Widget.LinkKind.Cable"] = "Cable",
        ["Widget.LinkKind.Wifi"] = "Wi-Fi",
        ["Widget.LinkKind.None"] = "No active link",
        ["Widget.Offline"] = "Offline",
        ["Widget.Connecting"] = "Connecting...",
        ["Widget.Badge.Failover"] = "Failover",
        ["Widget.Badge.AwaitingChoice"] = "Awaiting choice",
        ["Widget.ExpandTooltip"] = "Expand widget",
        ["Widget.CollapseTooltip"] = "Collapse widget",
        ["Widget.LossLabel"] = "Loss",
        ["Widget.JitterLabel"] = "Jitter",
        ["Widget.Menu.OpenApp"] = "Open TsundereRoute",
        ["Widget.Menu.Compact"] = "Compact",
        ["Widget.Menu.Expanded"] = "Expanded",
        ["Widget.Menu.Opacity"] = "Opacity",
        ["Widget.Menu.Opacity100"] = "100%",
        ["Widget.Menu.Opacity85"] = "85%",
        ["Widget.Menu.Opacity70"] = "70%",
        ["Widget.Menu.LockPosition"] = "Lock position",
        ["Widget.Menu.Close"] = "Close widget"
    };

    public static readonly IReadOnlyDictionary<string, string> Indonesian = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["App.Name"] = "TsundereRoute",
        ["App.Description"] = "Pengalih koneksi otomatis dan pemantau latensi jaringan untuk Windows.",

        ["Nav.Dashboard"] = "Dasbor",
        ["Nav.PingTracer"] = "Ping Tracer",
        ["Nav.Settings"] = "Pengaturan",
        ["Nav.About"] = "Tentang",

        ["Banner.BackendNotRunning.Title"] = "Layanan backend tidak berjalan",
        ["Banner.BackendNotRunning.Message"] = "Layanan TsundereRoute tidak dapat dijangkau. Jalankan layanan latar belakang untuk melanjutkan pemantauan.",
        ["Banner.Unauthorized.Title"] = "Autentikasi gagal",
        ["Banner.Unauthorized.Message"] = "Token sesi ditolak oleh backend. Coba lagi untuk memuat ulang kredensial.",
        ["Banner.Retry"] = "Coba lagi",

        ["Dashboard.Title"] = "Dasbor",
        ["Dashboard.SummaryHeading"] = "Ringkasan koneksi",
        ["Dashboard.ActiveLink"] = "Jalur aktif",
        ["Dashboard.Mode"] = "Mode",
        ["Dashboard.Latency"] = "Latensi",
        ["Dashboard.LinksHeading"] = "Jalur yang dipantau",
        ["Dashboard.PrimaryLink"] = "Utama",
        ["Dashboard.SecondaryLink"] = "Cadangan",
        ["Dashboard.WaitingIdle"] = "Menunggu status langsung dari backend. Bukannya aku tidak sabar atau apa, ya.",
        ["Dashboard.NoActiveLink"] = "Tidak ada",
        ["Dashboard.LatencyUnit"] = "ms",
        ["Dashboard.LatencyUnknown"] = "--",
        ["Dashboard.PendingApproval"] = "Menunggu konfirmasi",

        ["Mode.Auto"] = "Otomatis",
        ["Mode.ForcePrimary"] = "Paksa utama",
        ["Mode.ForceSecondary"] = "Paksa cadangan",

        ["State.Healthy"] = "Normal",
        ["State.Degraded"] = "Menurun",
        ["State.Down"] = "Mati",
        ["State.Disconnected"] = "Terputus",
        ["State.Unknown"] = "Tidak diketahui",

        ["Connection.Connecting"] = "Menyambungkan...",
        ["Connection.Connected"] = "Terhubung",
        ["Connection.BackendNotRunning"] = "Backend tidak berjalan",
        ["Connection.Unauthorized"] = "Tidak sah",

        ["PingTracer.Title"] = "Ping Tracer",
        ["PingTracer.Placeholder"] = "Grafik latensi multi-host dan preset target akan tampil di sini.",

        ["Settings.Title"] = "Pengaturan",
        ["Settings.LanguageLabel"] = "Bahasa tampilan",
        ["Settings.LanguageAuto"] = "Bawaan sistem",
        ["Settings.LanguageEnglish"] = "English",
        ["Settings.LanguageIndonesian"] = "Bahasa Indonesia",
        ["Settings.Placeholder"] = "Pengaturan adapter, probe, Wi-Fi, dan notifikasi akan tampil di sini.",

        ["About.Title"] = "Tentang",
        ["About.VersionLabel"] = "Versi",
        ["About.RuntimeLabel"] = "Runtime",
        ["About.RuntimeValue"] = "WinUI 3 (.NET 10)",

        ["Widget.Title"] = "Widget TsundereRoute",
        ["Widget.LinkKind.Cable"] = "Kabel",
        ["Widget.LinkKind.Wifi"] = "Wi-Fi",
        ["Widget.LinkKind.None"] = "Tidak ada jalur aktif",
        ["Widget.Offline"] = "Offline",
        ["Widget.Connecting"] = "Menyambungkan...",
        ["Widget.Badge.Failover"] = "Cadangan",
        ["Widget.Badge.AwaitingChoice"] = "Menunggu pilihan",
        ["Widget.ExpandTooltip"] = "Perluas widget",
        ["Widget.CollapseTooltip"] = "Ciutkan widget",
        ["Widget.LossLabel"] = "Hilang",
        ["Widget.JitterLabel"] = "Jitter",
        ["Widget.Menu.OpenApp"] = "Buka TsundereRoute",
        ["Widget.Menu.Compact"] = "Ringkas",
        ["Widget.Menu.Expanded"] = "Diperluas",
        ["Widget.Menu.Opacity"] = "Opasitas",
        ["Widget.Menu.Opacity100"] = "100%",
        ["Widget.Menu.Opacity85"] = "85%",
        ["Widget.Menu.Opacity70"] = "70%",
        ["Widget.Menu.LockPosition"] = "Kunci posisi",
        ["Widget.Menu.Close"] = "Tutup widget"
    };
}
