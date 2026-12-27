using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Tizen.Applications;

namespace Tailfin
{
    // The background half of the package. Web apps can't start processes, so
    // the setup page launches this service and it runs the engine.
    sealed class EngineService : ServiceApplication
    {
        private Supervisor _supervisor;

        protected override void OnCreate()
        {
            base.OnCreate();
            TizenSynchronizationContext.Initialize();
            var main = SynchronizationContext.Current;
            _supervisor = new Supervisor(
                Path.Combine(DirectoryInfo.Resource, "engine"),
                DirectoryInfo.Data,
                line => Tizen.Log.Info("Tailfin", line),
                // Exit has to run on the main loop.
                () => main.Post(_ => Exit(), null));
            _supervisor.Start();
        }

        // The app launches the service with the token it will use for the
        // engine's API; see requireToken in engine/app.go.
        protected override void OnAppControlReceived(AppControlReceivedEventArgs e)
        {
            base.OnAppControlReceived(e);
            object token;
            try { token = e.ReceivedAppControl.ExtraData.Get("token"); }
            catch (KeyNotFoundException) { return; }
            // Web apps can only send lists.
            if (token is IEnumerable<string> list) token = list.FirstOrDefault();
            if (token is string s && s != "") _supervisor.SetToken(s);
        }

        protected override void OnTerminate()
        {
            _supervisor?.Stop();
            base.OnTerminate();
        }

        static void Main(string[] args)
        {
            new EngineService().Run(args);
        }
    }
}
