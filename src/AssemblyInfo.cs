using System.Reflection;

// Informasi versi yang tampil di Properti berkas > Detail (dan di Task Manager). Nomor versi diambil dari Version.cs
// (satu-satunya sumber), jadi cukup mengubah Version.cs saat merilis.
[assembly: AssemblyTitle("wiios")]
[assembly: AssemblyProduct("wiios")]
[assembly: AssemblyDescription("Menu bar, Dock, dan notch ala macOS untuk Windows 11")]
[assembly: AssemblyCompany("OriaAs-sans")]
[assembly: AssemblyCopyright("Copyright (c) 2026 OriaAs-sans. Lisensi MIT")]
[assembly: AssemblyVersion(Wiios.AppVersion.Text + ".0")]
[assembly: AssemblyFileVersion(Wiios.AppVersion.Text + ".0")]
[assembly: AssemblyInformationalVersion(Wiios.AppVersion.Text)]
