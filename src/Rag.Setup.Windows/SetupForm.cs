namespace Rag.Setup.Windows;

internal sealed class SetupForm : Form
{
    private readonly TabControl steps = new() { Dock = DockStyle.Fill };
    private readonly RadioButton local = new() { Text = "Sin cuentas: todas las personas comparten el acceso", Checked = true, AutoSize = true };
    private readonly RadioButton open = new() { Text = "Sin cuentas ni seguridad: consulta y administración abiertas (HTTP)", AutoSize = true };
    private readonly RadioButton windows = new() { Text = "Cuentas de Windows: acceso por usuario o grupo", AutoSize = true };
    private readonly RadioButton accounts = new() { Text = "Cuentas propias del RAG (todavía no disponible)", Enabled = false, AutoSize = true };
    private readonly TextBox admin = new() { Text = Environment.UserDomainName + "\\" + Environment.UserName, Dock = DockStyle.Fill };
    private readonly TextBox web = new() { Dock = DockStyle.Fill };
    private readonly TextBox state = new() { Dock = DockStyle.Fill };
    private readonly TextBox output = new() { Dock = DockStyle.Fill };
    private readonly NumericUpDown port = new() { Minimum = 1024, Maximum = 65535, Value = 5078, Width = 100 };
    private readonly CheckBox network = new() { Text = "Permitir acceso desde otros equipos", AutoSize = true };
    private readonly TextBox bind = new() { Text = "0.0.0.0", Dock = DockStyle.Fill };
    private readonly NumericUpDown networkPort = new() { Minimum = 1024, Maximum = 65535, Value = 5079, Width = 100 };
    private readonly TextBox publicName = new() { Dock = DockStyle.Fill };
    private readonly TextBox certificate = new() { Dock = DockStyle.Fill };
    private readonly Label networkNote = LabelText("");
    private readonly TextBox extra = new() { Multiline = true, ScrollBars = ScrollBars.Vertical, Height = 95, Dock = DockStyle.Fill };
    private readonly TextBox summary = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill };
    private readonly Button back = new() { Text = "Atrás", AutoSize = true };
    private readonly Button next = new() { Text = "Siguiente", AutoSize = true };
    private readonly Button save = new() { Text = "Crear configuración", AutoSize = true, Enabled = false };

    public SetupForm()
    {
        Text = "Asistente de configuración de RAG"; MinimumSize = new Size(720, 600); Size = new Size(840, 720); StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Font;
        admin.AccessibleName = "Cuenta o grupo administrador de Windows"; web.AccessibleName = "Archivo Rag.Web.dll";
        state.AccessibleName = "Carpeta de datos"; output.AccessibleName = "Carpeta de configuración"; port.AccessibleName = "Puerto local";
        bind.AccessibleName = "Dirección de escucha"; networkPort.AccessibleName = "Puerto de red"; publicName.AccessibleName = "Nombre o dirección pública";
        certificate.AccessibleName = "Certificado PFX"; extra.AccessibleName = "Opciones adicionales"; summary.AccessibleName = "Resumen de configuración";
        var modePage = Page("1. Acceso");
        Add(modePage, LabelText("¿Cómo quieres controlar el acceso?"));
        Add(modePage, open); Add(modePage, local); Add(modePage, windows); Add(modePage, accounts);
        Add(modePage, LabelText("Sin cuentas, quien pueda conectarse comparte el acceso. Con Windows, el administrador se identifica con una cuenta existente."));
        Add(modePage, LabelText("Cuenta o grupo Windows del primer administrador")); Add(modePage, admin);
        var installPage = Page("2. Instalación");
        Add(installPage, LabelText("Archivo de la aplicación (Rag.Web.dll)")); Add(installPage, Browse(web, false));
        Add(installPage, LabelText("Carpeta de datos existente")); Add(installPage, Browse(state, true));
        Add(installPage, LabelText("Carpeta donde crear la configuración y el lanzador")); Add(installPage, Browse(output, true));
        Add(installPage, LabelText("Puerto para usar RAG desde este equipo")); Add(installPage, port);
        Add(installPage, LabelText("Opciones adicionales de la instalación (opcional): una línea para la opción y otra para su valor. Ejemplo: --library y, en la siguiente línea, su identificador.")); Add(installPage, extra);
        var networkPage = Page("3. Red");
        Add(networkPage, network); Add(networkPage, LabelText("Dirección de escucha (0.0.0.0 para todas las interfaces IPv4 en modo sin cuentas; con Windows, indica la IP de este equipo)")); Add(networkPage, bind);
        Add(networkPage, LabelText("Puerto de red")); Add(networkPage, networkPort);
        Add(networkPage, LabelText("Nombre o dirección con que abrirán el RAG los demás equipos")); Add(networkPage, publicName);
        Add(networkPage, LabelText("Certificado HTTPS PFX para ese nombre")); Add(networkPage, Browse(certificate, false));
        Add(networkPage, networkNote);
        var final = new TabPage("4. Revisar"); final.Controls.Add(summary); steps.TabPages.Add(final);
        var footer = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 54, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(8) };
        footer.Controls.Add(save); footer.Controls.Add(next); footer.Controls.Add(back);
        Controls.Add(steps); Controls.Add(footer);
        back.Click += (_, _) => { if (steps.SelectedIndex > 0) steps.SelectedIndex--; };
        next.Click += (_, _) => { if (steps.SelectedIndex < steps.TabCount - 1) steps.SelectedIndex++; };
        steps.SelectedIndexChanged += (_, _) => RefreshStep();
        local.CheckedChanged += (_, _) => UpdateControls(); open.CheckedChanged += (_, _) => UpdateControls(); windows.CheckedChanged += (_, _) => UpdateControls(); network.CheckedChanged += (_, _) => UpdateControls();
        save.Click += (_, _) => SaveConfiguration();
        UpdateControls(); RefreshStep();
    }

    private TabPage Page(string name)
    {
        var tab = new TabPage(name) { AutoScroll = true, Padding = new Padding(16) };
        var layout = new FlowLayoutPanel { Dock = DockStyle.Top, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Padding = new Padding(4) };
        tab.Controls.Add(layout); steps.TabPages.Add(tab); return tab;
    }
    private static void Add(TabPage page, Control c) { c.Margin = new Padding(3, 5, 3, 5); if (c is TextBox or TableLayoutPanel) c.Width = 720; ((FlowLayoutPanel)page.Controls[0]).Controls.Add(c); }
    private static Label LabelText(string text) => new() { Text = text, AutoSize = true, MaximumSize = new Size(710, 0) };
    private static Control Browse(TextBox text, bool folder)
    {
        var row = new TableLayoutPanel { Height = 32, ColumnCount = 2, Margin = new Padding(0), Width = 720 };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var button = new Button { Text = "Examinar…", AutoSize = true };
        button.Click += (_, _) =>
        {
            if (folder) { using var dialog = new FolderBrowserDialog { Description = "Selecciona una carpeta" }; if (dialog.ShowDialog() == DialogResult.OK) text.Text = dialog.SelectedPath; }
            else { using var dialog = new OpenFileDialog { Filter = "Archivos|*.*" }; if (dialog.ShowDialog() == DialogResult.OK) text.Text = dialog.FileName; }
        };
        row.Controls.Add(text, 0, 0); row.Controls.Add(button, 1, 0); return row;
    }
    private void UpdateControls() { admin.Enabled = windows.Checked; bind.Enabled = network.Checked; networkPort.Enabled = network.Checked; publicName.Enabled = network.Checked && !open.Checked; certificate.Parent!.Enabled = network.Checked && !open.Checked; networkNote.Text = open.Checked ? "Modo abierto: no necesitas certificado ni contraseña. El asistente no cambia el firewall." : "La contraseña del certificado se pedirá al iniciar el servidor; no se guarda. El asistente no cambia el firewall."; }
    private SetupOptions Options() => new(open.Checked ? "open" : local.Checked ? "local" : windows.Checked ? "windows" : "pending", web.Text.Trim(), state.Text.Trim(), output.Text.Trim(), (int)port.Value,
        admin.Text.Trim(), network.Checked, bind.Text.Trim(), (int)networkPort.Value, publicName.Text.Trim(), certificate.Text.Trim(), extra.Lines.Select(x => x.Trim()).Where(x => x.Length != 0).ToArray());
    private void RefreshStep()
    {
        back.Enabled = steps.SelectedIndex > 0; next.Enabled = steps.SelectedIndex < steps.TabCount - 1; save.Enabled = !next.Enabled;
        if (save.Enabled)
        {
            var x = Options();
            summary.Text = $"Acceso: {(x.Mode == "open" ? "Sin cuentas ni seguridad" : x.Mode == "local" ? "Sin cuentas; HTTPS si se usa la red" : "Windows; administrador: " + x.Admin)}\r\nAplicación: {x.Web}\r\nDatos: {x.State}\r\nDestino: {x.Output}\r\nPuerto local: {x.Port}\r\nRed: {(x.Network ? x.Mode == "open" ? $"HTTP abierto en {x.Bind}:{x.NetworkPort}, sin certificado" : $"HTTPS, {x.PublicName}:{x.NetworkPort}; certificado {x.Certificate}" : "solo este equipo")}\r\n\r\nEl asistente creará archivos nuevos y no reiniciará el servidor.\r\n" + (x.Network && x.Mode is "local" or "open" ? "\r\nAviso: quien pueda conectarse tendrá el acceso compartido, incluida la administración.\r\n" : "") + "\r\nLas cuentas propias del RAG aún no están disponibles.";
        }
    }
    private void SaveConfiguration()
    {
        try { var x = Options(); SetupWriter.Write(x); MessageBox.Show(this, "Configuración creada en:\n" + x.Output + "\n\nPara iniciar, ejecuta Iniciar-RAG.ps1. El servidor actual no se modificó.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information); }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or System.Security.SecurityException) { MessageBox.Show(this, ex.Message, "Revisa la configuración", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
    }
}
