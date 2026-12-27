using Microsoft.Extensions.DependencyInjection;

namespace Apps2Samsung.Mobile;

public partial class App : Application
{
	public App()
	{
		InitializeComponent();
		// The design tokens (Core) as resources, before any page is built.
		Apps2Samsung.Mobile.Resources.Styles.DesignTheme.Apply(this);
	}

	protected override Window CreateWindow(IActivationState? activationState)
	{
		var services = activationState!.Context.Services;
		return new Window(new NavigationPage(services.GetRequiredService<Tailfin.Phone.StartPage>()));
	}
}
