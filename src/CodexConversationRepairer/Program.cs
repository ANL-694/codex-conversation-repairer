namespace CodexConversationRepairer;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        if (IncidentRecoveryArguments.IsRecoveryRequest(args))
        {
            if (!IncidentRecoveryArguments.TryParse(args, out var options, out var error))
            {
                MessageBox.Show(error, "恢复参数无效", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            Application.Run(new IncidentRecoveryForm(AppPaths.Default, options!));
            return;
        }

        Application.Run(new MainForm(AppPaths.Default));
    }
}
