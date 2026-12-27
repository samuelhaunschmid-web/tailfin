using Apps2Samsung.Certificate;
using Apps2Samsung.Configuration;
using Apps2Samsung.Interfaces;
using Apps2Samsung.Packaging;
using Apps2Samsung.Services;
using Apps2Samsung.Mobile.Pages;
using Apps2Samsung.Mobile.Services;
using Microsoft.Extensions.Logging;
using TizenSdb.SdbClient;

namespace Apps2Samsung.Mobile;

public static class MauiProgram
{
	public static MauiApp CreateMauiApp()
	{
		// Persist Trace diagnostics to a file so the mobile app is actually debuggable (shared infra
		// with the desktop head). Previously mobile only logged to the transient Android console.
		Apps2Samsung.Diagnostics.FileLog.Initialize(System.IO.Path.Combine(FileSystem.AppDataDirectory, "Logs"));

		var builder = MauiApp.CreateBuilder();
		builder
			.UseMauiApp<App>()
			.ConfigureFonts(fonts =>
			{
				fonts.AddFont("OpenSans-Regular.ttf", "OpenSansRegular");
				fonts.AddFont("OpenSans-Semibold.ttf", "OpenSansSemibold");
			});
#if ANDROID
		// Fit the pages' field styling to the native Material 3 controls (see NativeControls).
		NativeControls.Configure();
		// "Use system theme": the phone's font in place of Open Sans (see SystemFontManager; a
		// pass-through while the setting is off).
		builder.Services.AddSingleton<IFontManager>(sp =>
			new SystemFontManager(new FontManager(sp.GetRequiredService<IFontRegistrar>(), sp)));
#endif

		// --------------------
		// Shared Core services
		// --------------------
		// The TV scan is fully portable. This head has no arp vendor lookup and no SDB-backed
		// name resolver yet, so NetworkService runs with those left null, detection relies only
		// on the open debug/REST ports, so found TVs still come back (just without a friendly name).
		// On Android, NetworkInterface doesn't reliably classify the Wi-Fi adapter as
		// Ethernet/Wireless80211 and IPv4Mask is unavailable, so the Core scan's interface
		// enumeration yields nothing. LocalNetworks reads the interfaces through the Java API
		// instead (real addresses and masks, the phone's own hotspot included, #920) and hands
		// every LAN-side network to the scanner; the socket-derived seed stays as the fallback
		// for a phone where that enumeration yields nothing (then: the phone's /24, as before).
		// Shared settings contract, the mobile head's settings adapted to Core's IAppConfig, so the
		// shared cert/install/patcher services read settings uniformly across both heads.
		builder.Services.AddSingleton<IAppConfig, MobileAppConfig>();

		// 64 hosts at a time (128 sockets): a /24 in four rounds of at most a second each, and well
		// under the open-file limit an iOS process starts with, where the desktop's all-at-once sweep
		// of 500 sockets would fail with "too many open files" (#824).
		builder.Services.AddSingleton<INetworkService>(_ => new NetworkService(
			customIpProvider: LocalNetworks.ScanSeed,
			maxConcurrentHosts: 64,
			localNetworksProvider: LocalNetworks.Enumerate));

		// The SDB engine needs a writable directory to persist its RSA auth keypair (the desktop
		// uses the profile dir; Android and iOS have no ambient writable path, so point it at the
		// app's private data dir before any connection). Set once, process-wide.
		SdbTcpDevice.KeyDirectory = FileSystem.AppDataDirectory;
		// The relay's failure report names the device that failed; .NET's own interface list is empty
		// on Android, so tell Core where this phone's addresses are.
		Apps2Samsung.Sdb.SdbEndpoint.LocalAddresses = () =>
			LocalNetworks.Enumerate().Select(network => network.Address.ToString()).ToList();
		builder.Services.AddSingleton<ISdbEngine, Apps2Samsung.Sdb.InProcessSdbEngine>();

		// Samsung account OAuth (WebView + in-app loopback listener), provides the token bundle
		// the certificate provisioning needs.
		builder.Services.AddSingleton<ISamsungLoginService, SamsungLoginService>();

		// Certificate provisioning: a plain HttpClient for the Samsung REST calls, the shared cert
		// service against Samsung's production endpoints, and the mobile provisioner that ties in
		// the DUID lookup + bundled CA files.
		builder.Services.AddSingleton(new HttpClient());
		builder.Services.AddSingleton<ITizenCertificateService>(sp =>
			new TizenCertificateService(sp.GetRequiredService<HttpClient>(), CertificateEndpoints.Default));
		// Shared reuse-aware provisioning: reuses a valid profile covering the TV and only logs in
		// when it must (re)generate. Depends on the shared cert service + this head's login service.
		builder.Services.AddSingleton<CertificateProvisioningService>();
		// The certificate authorities in use (#1153): the shipped ones, or a newer set the user agreed to download.
		builder.Services.AddSingleton(_ => new AuthorityStore(
			Path.Combine(FileSystem.AppDataDirectory, "Authorities"), CertificateProvisioner.ShippedCaPath));
		builder.Services.AddSingleton<CertificateProvisioner>();
		builder.Services.AddSingleton<CertificateFlow>();

		// Install on a Samsung TV (resign -> [permit] -> install). Upstream's package patchers are left out.
		builder.Services.AddSingleton<WgtInstaller>();

		builder.Services.AddSingleton<TvSelection>();
		builder.Services.AddSingleton<Tailfin.Phone.LgSession>();
		builder.Services.AddTransient<Tailfin.Phone.StartPage>();

#if DEBUG
		builder.Logging.AddDebug();
#endif

		return builder.Build();
	}
}
