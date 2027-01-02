using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using QRCoder;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace LanWebcam.VirtualCamera
{
    public sealed class MainForm : Form
    {
        private readonly VirtualCamEngine _engine = new VirtualCamEngine();
        private readonly FileServer _fileServer;
        private readonly string _shareDir;
        private readonly byte[] _pageBytes;

        // Camera tab controls
        private TextBox _txtUrl;
        private PillButton _btnToggle;
        private PictureBox _preview;
        private Label _lblStream;
        private Label _lblCamera;
        private PillButton _btnCamera;

        // Files tab controls
        private Label _lblServerStatus;
        private ListBox _lstUrls;
        private PictureBox _picQr;
        private DarkListView _lvFiles;
        private Label _lblShareDir;

        // Screen tab controls
        private readonly ScrcpyController _scrcpy = new ScrcpyController();
        private TransparentPanel _screenPage;
        private PillButton _btnScrcpy;
        private Label _lblScrcpyStatus;
        private Label _lblScrcpyDevice;
        private Panel _scrcpyHost;
        private Label _lblScreenHint;
        private bool _scrcpyActive;

        // Layout
        private TabStrip _tabs;
        private TransparentPanel _cameraPage;
        private TransparentPanel _filesPage;
        private PillLabel _statusPill;

        private Timer _timer;
        private bool _running;
        private bool _cameraInstalled;
        private string _cameraError;
        private int _refreshCounter;
        private int _deviceCounter;
        private bool _stopping;

        public MainForm() : this(true)
        {
        }

        public MainForm(bool registerCamera)
        {
            _pageBytes = LoadPageBytes();
            _shareDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "shared");
            _fileServer = new FileServer(_shareDir, 8080, _pageBytes);

            Text = "LAN Tools — файлы и камера";
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(620, 900);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            Font = Ui.BodyFont;
            BackColor = Ui.Background;
            ForeColor = Ui.TextPrimary;
            DoubleBuffered = true;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);

            BuildUi();

            string saved = SettingsStore.LoadUrl();
            if (saved.Length > 0) _txtUrl.Text = saved;

            CheckCameraRegistration(registerCamera);

            bool started = _fileServer.Start();
            UpdateFileServerStatus(started);
            UpdateQrCode();

            _timer = new Timer();
            _timer.Interval = 200;
            _timer.Tick += OnTimerTick;
            _timer.Start();

            UpdateUi();
            RefreshFileList();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            DarkTitleBar.Apply(Handle);
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            Rectangle r = ClientRectangle;
            if (r.Width <= 0 || r.Height <= 0) return;
            using (LinearGradientBrush brush = new LinearGradientBrush(
                new Rectangle(0, 0, r.Width, r.Height + 1),
                Ui.BackgroundTop,
                Ui.BackgroundBottom,
                90f))
            {
                e.Graphics.FillRectangle(brush, r);
            }
        }

        private static byte[] LoadPageBytes()
        {
            try
            {
                var asm = typeof(MainForm).Assembly;
                using (var s = asm.GetManifestResourceStream("LanWebcam.VirtualCamera.index.html"))
                {
                    if (s != null)
                    {
                        using (var ms = new System.IO.MemoryStream())
                        {
                            s.CopyTo(ms);
                            return ms.ToArray();
                        }
                    }
                }
            }
            catch { }
            return Encoding.UTF8.GetBytes("<html><body>LAN Share</body></html>");
        }

        private static Label AddLabel(
            Control parent,
            string text,
            Font font,
            Color color,
            int x,
            int y,
            int width,
            int height)
        {
            Label label = new Label();
            label.Text = text;
            label.Font = font;
            label.ForeColor = color;
            label.BackColor = Color.Transparent;
            label.AutoSize = false;
            label.Location = new Point(x, y);
            label.Size = new Size(width, height);
            parent.Controls.Add(label);
            return label;
        }

        private static PillButton AddButton(
            Control parent,
            string text,
            PillButton button,
            int x,
            int y,
            int width,
            int height)
        {
            button.Text = text;
            button.Location = new Point(x, y);
            button.Size = new Size(width, height);
            parent.Controls.Add(button);
            return button;
        }

        private static PillButton OutlinedButton()
        {
            PillButton button = new PillButton();
            button.FillColor = Ui.SurfaceVariant;
            button.HoverColor = Color.FromArgb(0x1F, 0x2E, 0x42);
            button.BorderColor = Ui.Stroke;
            button.TextColor = Ui.TextPrimary;
            button.Radius = 14;
            return button;
        }

        private static CardPanel AddCard(Control parent, int x, int y, int width, int height)
        {
            CardPanel card = new CardPanel();
            card.Location = new Point(x, y);
            card.Size = new Size(width, height);
            parent.Controls.Add(card);
            return card;
        }

        private void BuildUi()
        {
            LogoTile logo = new LogoTile();
            logo.Location = new Point(20, 16);
            Controls.Add(logo);

            Label title = new Label();
            title.Text = "LAN Tools";
            title.Font = Ui.TitleFont;
            title.ForeColor = Ui.TextPrimary;
            title.BackColor = Color.Transparent;
            title.AutoSize = true;
            title.Location = new Point(84, 12);
            Controls.Add(title);

            Label subtitle = new Label();
            subtitle.Text = "Камера и файлы в локальной сети";
            subtitle.Font = Ui.SubtitleFont;
            subtitle.ForeColor = Ui.TextMuted;
            subtitle.BackColor = Color.Transparent;
            subtitle.AutoSize = true;
            subtitle.Location = new Point(86, 48);
            Controls.Add(subtitle);

            _statusPill = new PillLabel();
            _statusPill.Text = "Остановлено";
            _statusPill.Location = new Point(464, 22);
            _statusPill.Size = new Size(136, 32);
            Controls.Add(_statusPill);

            _tabs = new TabStrip(new string[] { "Камера", "Файлы", "Телефон" });
            _tabs.Location = new Point(20, 78);
            _tabs.Size = new Size(580, 42);
            _tabs.SelectedIndexChanged += OnTabChanged;
            Controls.Add(_tabs);

            _cameraPage = new TransparentPanel();
            _cameraPage.Location = new Point(0, 126);
            _cameraPage.Size = new Size(620, 774);
            Controls.Add(_cameraPage);

            _filesPage = new TransparentPanel();
            _filesPage.Location = new Point(0, 126);
            _filesPage.Size = new Size(620, 774);
            _filesPage.Visible = false;
            Controls.Add(_filesPage);

            _screenPage = new TransparentPanel();
            _screenPage.Location = new Point(0, 126);
            _screenPage.Size = new Size(620, 774);
            _screenPage.Visible = false;
            Controls.Add(_screenPage);

            BuildCameraPage();
            BuildFilesPage();
            BuildScreenPage();
        }

        private void BuildScreenPage()
        {
            // scrcpy control card
            CardPanel screenCard = AddCard(_screenPage, 20, 2, 580, 174);
            AddLabel(screenCard, "ЭКРАН ТЕЛЕФОНА", Ui.SectionFont, Ui.TextMuted, 20, 14, 400, 16);
            AddLabel(
                screenCard,
                "Подключите телефон по USB, включите отладку по USB и разрешите доступ на телефоне.\r\n" +
                "Нажмите «Запустить экран» — изображение телефона откроется здесь, а мышь и клавиатура будут управлять им.",
                Ui.SmallFont,
                Ui.TextSecondary,
                20,
                38,
                540,
                52);

            _lblScrcpyDevice = AddLabel(screenCard, "Проверка подключения…", Ui.BodyFont, Ui.TextMuted, 20, 92, 540, 20);
            _lblScrcpyDevice.AutoEllipsis = true;

            _btnScrcpy = AddButton(screenCard, "Запустить экран", new PillButton(), 20, 120, 240, 42);
            _btnScrcpy.Click += OnScrcpyButtonClick;

            PillButton findDevice = AddButton(screenCard, "Найти телефон", OutlinedButton(), 276, 120, 180, 42);
            findDevice.Click += delegate { RefreshDevices(); };

            _lblScrcpyStatus = AddLabel(screenCard, "", Ui.SmallFont, Ui.TextMuted, 472, 132, 92, 18);

            // Embedded scrcpy window card
            CardPanel hostCard = AddCard(_screenPage, 20, 190, 580, 560);
            _scrcpyHost = new Panel();
            _scrcpyHost.Location = new Point(16, 16);
            _scrcpyHost.Size = new Size(548, 528);
            _scrcpyHost.BackColor = Ui.PreviewBackground;
            _scrcpyHost.Region = new Region(Ui.RoundedRect(new Rectangle(0, 0, 548, 528), 14));
            _scrcpyHost.Resize += delegate { _scrcpy.UpdateHostSize(_scrcpyHost.Size); };
            hostCard.Controls.Add(_scrcpyHost);

            _lblScreenHint = new Label();
            _lblScreenHint.Text = "Экран телефона появится здесь";
            _lblScreenHint.Font = Ui.StreamFont;
            _lblScreenHint.ForeColor = Ui.TextMuted;
            _lblScreenHint.BackColor = Color.Transparent;
            _lblScreenHint.TextAlign = ContentAlignment.MiddleCenter;
            _lblScreenHint.Location = new Point(0, 0);
            _lblScreenHint.Size = _scrcpyHost.Size;
            _scrcpyHost.Controls.Add(_lblScreenHint);
        }

        private void BuildCameraPage()
        {
            // Address card
            CardPanel addressCard = AddCard(_cameraPage, 20, 2, 580, 132);
            AddLabel(addressCard, "АДРЕС ТЕЛЕФОНА", Ui.SectionFont, Ui.TextMuted, 20, 14, 400, 16);

            InputBox urlBox = new InputBox();
            urlBox.Location = new Point(20, 40);
            urlBox.Size = new Size(350, 44);
            addressCard.Controls.Add(urlBox);
            _txtUrl = urlBox.Box;
            _txtUrl.KeyDown += OnUrlKeyDown;

            _btnToggle = AddButton(addressCard, "Запустить", new PillButton(), 382, 40, 178, 44);
            _btnToggle.Click += OnToggleClick;

            AddLabel(
                addressCard,
                "Скопируйте адрес из приложения LAN Webcam на телефоне. Например: http://192.168.1.5:8080",
                Ui.SmallFont,
                Ui.TextMuted,
                20,
                94,
                540,
                32);

            // Preview card
            CardPanel previewCard = AddCard(_cameraPage, 20, 146, 580, 384);
            _preview = new PictureBox();
            _preview.Location = new Point(20, 18);
            _preview.Size = new Size(540, 308);
            _preview.BackColor = Ui.PreviewBackground;
            _preview.SizeMode = PictureBoxSizeMode.Zoom;
            _preview.Region = new Region(Ui.RoundedRect(new Rectangle(0, 0, 540, 308), 14));
            previewCard.Controls.Add(_preview);

            _lblStream = AddLabel(previewCard, "Не подключено", Ui.StreamFont, Ui.TextMuted, 22, 336, 536, 22);
            _lblCamera = AddLabel(previewCard, "", Ui.BodyFont, Ui.TextSecondary, 22, 358, 536, 20);
            _lblCamera.AutoEllipsis = true;

            // Virtual camera card
            CardPanel cameraCard = AddCard(_cameraPage, 20, 542, 580, 204);
            AddLabel(cameraCard, "ВИРТУАЛЬНАЯ КАМЕРА", Ui.SectionFont, Ui.TextMuted, 20, 14, 400, 16);
            AddLabel(
                cameraCard,
                "1. Запустите трансляцию в приложении LAN Webcam на телефоне.\r\n" +
                "2. Введите адрес телефона и нажмите «Запустить».\r\n" +
                "3. В Discord выберите камеру «LAN Webcam Virtual Camera».\r\n" +
                "Если Discord не видит камеру, перезапустите его после первого запуска программы.",
                Ui.SmallFont,
                Ui.TextSecondary,
                20,
                38,
                540,
                96);

            _btnCamera = AddButton(cameraCard, "Установить камеру", OutlinedButton(), 20, 146, 264, 42);
            _btnCamera.Click += OnCameraButtonClick;

            PillButton btnQrCamera = AddButton(cameraCard, "Показать QR камеры", OutlinedButton(), 296, 146, 264, 42);
            btnQrCamera.Click += delegate { ShowCameraQr(); };
        }

        private void BuildFilesPage()
        {
            // Shared folder card
            CardPanel folderCard = AddCard(_filesPage, 20, 2, 580, 104);
            AddLabel(folderCard, "ПАПКА ОБМЕНА", Ui.SectionFont, Ui.TextMuted, 20, 14, 400, 16);
            _lblShareDir = AddLabel(folderCard, _shareDir, Ui.BodyFont, Ui.TextMuted, 20, 40, 392, 22);
            _lblShareDir.AutoEllipsis = true;
            PillButton openDir = AddButton(folderCard, "Открыть", OutlinedButton(), 428, 32, 132, 42);
            openDir.Click += delegate { try { System.Diagnostics.Process.Start(_shareDir); } catch { } };
            _lblServerStatus = AddLabel(folderCard, "", Ui.SmallFont, Ui.TextMuted, 20, 72, 540, 20);

            // Phone address card
            CardPanel phoneCard = AddCard(_filesPage, 20, 118, 580, 204);
            AddLabel(phoneCard, "АДРЕС ДЛЯ ТЕЛЕФОНА", Ui.SectionFont, Ui.TextMuted, 20, 14, 400, 16);

            _lstUrls = new ListBox();
            _lstUrls.Location = new Point(20, 40);
            _lstUrls.Size = new Size(372, 66);
            _lstUrls.BackColor = Ui.SurfaceVariant;
            _lstUrls.ForeColor = Ui.TextPrimary;
            _lstUrls.BorderStyle = BorderStyle.None;
            _lstUrls.Font = new Font("Consolas", 9.5F);
            _lstUrls.IntegralHeight = false;
            phoneCard.Controls.Add(_lstUrls);

            PillButton copyBtn = AddButton(phoneCard, "Копировать", OutlinedButton(), 20, 118, 150, 40);
            copyBtn.Click += delegate
            {
                if (_lstUrls.Items.Count > 0)
                {
                    try { Clipboard.SetText(_lstUrls.Items[0].ToString()); } catch { }
                }
            };
            AddLabel(
                phoneCard,
                "Подключите телефон к той же сети Wi-Fi. На телефоне откройте адрес и отправляйте файлы.",
                Ui.SmallFont,
                Ui.TextMuted,
                184,
                116,
                208,
                48);

            _picQr = new PictureBox();
            _picQr.Location = new Point(408, 40);
            _picQr.Size = new Size(152, 148);
            _picQr.BackColor = Color.White;
            _picQr.SizeMode = PictureBoxSizeMode.Zoom;
            _picQr.Region = new Region(Ui.RoundedRect(new Rectangle(0, 0, 152, 148), 14));
            phoneCard.Controls.Add(_picQr);

            // Files list card
            CardPanel filesCard = AddCard(_filesPage, 20, 334, 580, 400);
            AddLabel(filesCard, "ФАЙЛЫ В ОБЩЕЙ ПАПКЕ", Ui.SectionFont, Ui.TextMuted, 20, 18, 400, 16);

            PillButton refreshBtn = AddButton(filesCard, "Обновить", OutlinedButton(), 458, 10, 102, 34);
            refreshBtn.Radius = 12;
            refreshBtn.Font = Ui.SmallFont;
            refreshBtn.Click += delegate { RefreshFileList(); };

            _lvFiles = new DarkListView();
            _lvFiles.Location = new Point(20, 54);
            _lvFiles.Size = new Size(540, 286);
            _lvFiles.Columns.Add("Имя", 320);
            _lvFiles.Columns.Add("Размер", 100);
            _lvFiles.Columns.Add("Дата", 120);
            filesCard.Controls.Add(_lvFiles);

            PillButton deleteBtn = AddButton(filesCard, "Удалить выбранный файл", OutlinedButton(), 20, 350, 240, 40);
            deleteBtn.TextColor = Ui.DangerText;
            deleteBtn.Click += OnDeleteSelectedFile;
        }

        private void OnTabChanged(object sender, EventArgs e)
        {
            int index = _tabs.SelectedIndex;
            _cameraPage.Visible = index == 0;
            _filesPage.Visible = index == 1;
            _screenPage.Visible = index == 2;
            _statusPill.Visible = index == 0;
            if (index == 2 && !_scrcpyActive) RefreshDevices();
        }

        private void OnScrcpyButtonClick(object sender, EventArgs e)
        {
            if (_scrcpyActive || _scrcpy.IsRunning)
            {
                StopScreen();
            }
            else
            {
                StartScreen();
            }
        }

        private void RefreshDevices()
        {
            if (!_scrcpy.IsAvailable)
            {
                _lblScrcpyDevice.Text = "Компонент scrcpy не найден рядом с программой.";
                _lblScrcpyDevice.ForeColor = Ui.DangerText;
                return;
            }
            System.Collections.Generic.List<ScrcpyDevice> devices = _scrcpy.ListDevices();
            ScrcpyDevice ready = null;
            ScrcpyDevice unauthorized = null;
            ScrcpyDevice offline = null;
            foreach (ScrcpyDevice device in devices)
            {
                if (string.Equals(device.State, "device", StringComparison.OrdinalIgnoreCase))
                {
                    if (ready == null) ready = device;
                }
                else if (string.Equals(device.State, "unauthorized", StringComparison.OrdinalIgnoreCase))
                {
                    if (unauthorized == null) unauthorized = device;
                }
                else if (string.Equals(device.State, "offline", StringComparison.OrdinalIgnoreCase))
                {
                    if (offline == null) offline = device;
                }
            }
            if (ready != null)
            {
                _lblScrcpyDevice.Text = "Телефон: " + ready.Display;
                _lblScrcpyDevice.ForeColor = Ui.LiveText;
            }
            else if (unauthorized != null)
            {
                _lblScrcpyDevice.Text = "Подтвердите отладку по USB на телефоне.";
                _lblScrcpyDevice.ForeColor = Ui.StartText;
            }
            else if (offline != null)
            {
                _lblScrcpyDevice.Text = "Телефон недоступен (offline). Переподключите кабель.";
                _lblScrcpyDevice.ForeColor = Ui.StartText;
            }
            else
            {
                _lblScrcpyDevice.Text = "Телефон не найден. Подключите его по USB.";
                _lblScrcpyDevice.ForeColor = Ui.TextMuted;
            }
        }

        private void StartScreen()
        {
            if (!_scrcpy.IsAvailable)
            {
                _lblScrcpyStatus.Text = "Нет scrcpy";
                _lblScrcpyStatus.ForeColor = Ui.DangerText;
                MessageBox.Show(
                    this,
                    "Не найден компонент scrcpy в папке программы: " + _scrcpy.ScrcpyExe,
                    "LAN Tools",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
                return;
            }
            System.Collections.Generic.List<ScrcpyDevice> devices = _scrcpy.ListDevices();
            ScrcpyDevice ready = null;
            ScrcpyDevice unauthorized = null;
            foreach (ScrcpyDevice device in devices)
            {
                if (string.Equals(device.State, "device", StringComparison.OrdinalIgnoreCase))
                {
                    ready = device;
                    break;
                }
                if (string.Equals(device.State, "unauthorized", StringComparison.OrdinalIgnoreCase))
                {
                    unauthorized = device;
                }
            }
            if (ready == null)
            {
                if (unauthorized != null)
                {
                    _lblScrcpyDevice.Text = "Подтвердите отладку по USB на телефоне.";
                    _lblScrcpyDevice.ForeColor = Ui.StartText;
                }
                else
                {
                    _lblScrcpyDevice.Text = "Телефон не найден. Подключите его по USB.";
                    _lblScrcpyDevice.ForeColor = Ui.TextMuted;
                }
                return;
            }

            string error;
            if (!_scrcpy.Start(_scrcpyHost.Handle, _scrcpyHost.Size, ready.Serial, out error))
            {
                _lblScrcpyStatus.Text = "Ошибка";
                _lblScrcpyStatus.ForeColor = Ui.DangerText;
                _lblScrcpyDevice.Text = error;
                _lblScrcpyDevice.ForeColor = Ui.DangerText;
                return;
            }
            _scrcpyActive = true;
            _scrcpyDeviceName = ready.Display;
            _btnScrcpy.Text = "Остановить экран";
            ApplyScrcpyButtonStyle();
            _lblScrcpyStatus.Text = "Запуск…";
            _lblScrcpyStatus.ForeColor = Ui.StartText;
            _lblScreenHint.Visible = true;
        }

        private string _scrcpyDeviceName = "";

        private void StopScreen()
        {
            _scrcpy.Stop();
            _scrcpyActive = false;
            _scrcpyDeviceName = "";
            _lblScreenHint.Visible = true;
            _btnScrcpy.Text = "Запустить экран";
            ApplyScrcpyButtonStyle();
            _lblScrcpyStatus.Text = "Остановлен";
            _lblScrcpyStatus.ForeColor = Ui.TextMuted;
            RefreshDevices();
        }

        private void ApplyScrcpyButtonStyle()
        {
            if (_scrcpyActive)
            {
                _btnScrcpy.FillColor = Ui.StopBg;
                _btnScrcpy.HoverColor = Ui.StopHover;
                _btnScrcpy.TextColor = Ui.StopText;
                _btnScrcpy.BorderColor = Ui.Stroke;
            }
            else
            {
                _btnScrcpy.FillColor = Ui.Accent;
                _btnScrcpy.HoverColor = Ui.AccentHover;
                _btnScrcpy.TextColor = Ui.OnAccent;
                _btnScrcpy.BorderColor = Color.Empty;
            }
            _btnScrcpy.Invalidate();
        }

        private void PollScrcpy()
        {
            if (!_scrcpyActive) return;
            if (!_scrcpy.IsRunning)
            {
                // scrcpy closed by itself: phone disconnected or start failed.
                _scrcpy.Stop();
                _scrcpyActive = false;
                _scrcpyDeviceName = "";
                _lblScreenHint.Visible = true;
                _btnScrcpy.Text = "Запустить экран";
                ApplyScrcpyButtonStyle();
                _lblScrcpyStatus.Text = "Экран закрыт";
                _lblScrcpyStatus.ForeColor = Ui.TextMuted;
                RefreshDevices();
                return;
            }
            bool embedded = _scrcpy.Poll();
            if (embedded)
            {
                _lblScreenHint.Visible = false;
                _lblScrcpyStatus.Text = "В эфире";
                _lblScrcpyStatus.ForeColor = Ui.LiveText;
            }
        }

        private void ShowCameraQr()
        {
            string url = _txtUrl.Text.Trim();
            if (url.Length == 0)
            {
                MessageBox.Show(this, "Введите адрес камеры", "LAN Webcam", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            Form dlg = new Form();
            dlg.Text = "QR камеры";
            dlg.ClientSize = new Size(320, 396);
            dlg.StartPosition = FormStartPosition.CenterParent;
            dlg.FormBorderStyle = FormBorderStyle.FixedDialog;
            dlg.MaximizeBox = false;
            dlg.MinimizeBox = false;
            dlg.BackColor = Ui.Background;
            dlg.ForeColor = Ui.TextPrimary;
            dlg.Font = Ui.BodyFont;

            PictureBox pb = new PictureBox();
            pb.Location = new Point(50, 20);
            pb.Size = new Size(220, 220);
            pb.BackColor = Color.White;
            pb.SizeMode = PictureBoxSizeMode.Zoom;
            pb.Region = new Region(Ui.RoundedRect(new Rectangle(0, 0, 220, 220), 16));
            dlg.Controls.Add(pb);

            Label lbl = new Label();
            lbl.Text = url;
            lbl.Location = new Point(20, 250);
            lbl.Size = new Size(280, 52);
            lbl.AutoEllipsis = true;
            lbl.ForeColor = Ui.TextSecondary;
            lbl.BackColor = Color.Transparent;
            lbl.TextAlign = ContentAlignment.TopCenter;
            dlg.Controls.Add(lbl);

            PillButton okButton = new PillButton();
            okButton.Text = "OK";
            okButton.Location = new Point(110, 324);
            okButton.Size = new Size(100, 40);
            okButton.DialogResult = DialogResult.OK;
            dlg.Controls.Add(okButton);
            dlg.AcceptButton = okButton;

            try
            {
                using (QRCodeGenerator qrGenerator = new QRCodeGenerator())
                using (QRCodeData qrCodeData = qrGenerator.CreateQrCode(url, QRCodeGenerator.ECCLevel.Q))
                using (QRCode qrCode = new QRCode(qrCodeData))
                {
                    Bitmap img = qrCode.GetGraphic(8);
                    pb.Image = img;
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Не удалось создать QR: " + ex.Message, "LAN Webcam", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                dlg.Dispose();
                return;
            }

            dlg.ShowDialog(this);
            if (pb.Image != null) pb.Image.Dispose();
            dlg.Dispose();
        }

        private void OnDeleteSelectedFile(object sender, EventArgs e)
        {
            if (_lvFiles.SelectedItems.Count == 0) return;
            string name = _lvFiles.SelectedItems[0].Text;
            if (MessageBox.Show(this, "Удалить файл «" + name + "»?", "LAN Share", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            try
            {
                string path = Path.Combine(_shareDir, name);
                if (File.Exists(path)) File.Delete(path);
                RefreshFileList();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Не удалось удалить: " + ex.Message, "LAN Share", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void UpdateFileServerStatus(bool started)
        {
            if (started)
            {
                _lblServerStatus.Text = "Сервер запущен на порту " + _fileServer.Port;
                _lblServerStatus.ForeColor = Ui.LiveText;
            }
            else
            {
                _lblServerStatus.Text = "Не удалось запустить сервер на порту " + _fileServer.Port;
                _lblServerStatus.ForeColor = Ui.DangerText;
            }

            _lstUrls.Items.Clear();
            foreach (string url in GetUrls())
            {
                _lstUrls.Items.Add(url);
            }
        }

        private void UpdateQrCode()
        {
            if (_lstUrls.Items.Count == 0) return;
            string url = _lstUrls.Items[0].ToString();
            Task.Run(() =>
            {
                try
                {
                    using (QRCodeGenerator qrGenerator = new QRCodeGenerator())
                    using (QRCodeData qrCodeData = qrGenerator.CreateQrCode(url, QRCodeGenerator.ECCLevel.Q))
                    using (QRCode qrCode = new QRCode(qrCodeData))
                    {
                        Bitmap img = qrCode.GetGraphic(4);
                        this.Invoke(new Action(() =>
                        {
                            Image old = _picQr.Image;
                            _picQr.Image = img;
                            if (old != null) old.Dispose();
                        }));
                    }
                }
                catch
                {
                }
            });
        }

        private System.Collections.Generic.List<string> GetUrls()
        {
            System.Collections.Generic.List<string> urls = new System.Collections.Generic.List<string>();
            foreach (string ip in _fileServer.LanAddresses())
            {
                urls.Add("http://" + ip + ":" + _fileServer.Port);
            }
            if (urls.Count == 0) urls.Add("http://localhost:" + _fileServer.Port);
            return urls;
        }

        private void RefreshFileList()
        {
            _lvFiles.Items.Clear();
            try
            {
                DirectoryInfo dir = new DirectoryInfo(_shareDir);
                FileInfo[] files = dir.GetFiles();
                Array.Sort(files, delegate(FileInfo a, FileInfo b) { return b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc); });
                foreach (FileInfo fi in files)
                {
                    if (fi.Name.StartsWith(".")) continue;
                    if (fi.Attributes.HasFlag(FileAttributes.Hidden)) continue;
                    ListViewItem item = new ListViewItem(fi.Name);
                    item.SubItems.Add(FormatSize(fi.Length));
                    item.SubItems.Add(fi.LastWriteTime.ToString("dd.MM HH:mm"));
                    _lvFiles.Items.Add(item);
                }
            }
            catch { }
        }

        private static string FormatSize(long n)
        {
            if (n < 1024) return n + " Б";
            string[] units = new[] { "КБ", "МБ", "ГБ", "ТБ" };
            double v = n / 1024.0;
            int i = 0;
            while (v >= 1024 && i < units.Length - 1) { v /= 1024; i++; }
            return v.ToString("0.##") + " " + units[i];
        }

        private void OnUrlKeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter && !_running)
            {
                e.SuppressKeyPress = true;
                StartStreaming();
            }
        }

        private void OnToggleClick(object sender, EventArgs e)
        {
            if (_running)
            {
                StopStreaming();
            }
            else
            {
                StartStreaming();
            }
        }

        private void StartStreaming()
        {
            if (_stopping) return;
            string address = _txtUrl.Text.Trim();
            Uri uri;
            try
            {
                uri = StreamAddress.Normalize(address);
            }
            catch (Exception ex)
            {
                ShowInputError(ex.Message);
                return;
            }

            if (!_cameraInstalled)
            {
                CheckCameraRegistration(true);
            }

            _txtUrl.Text = address;
            SettingsStore.SaveUrl(address);
            _btnToggle.Enabled = false;
            try
            {
                _engine.Start(uri);
                _running = true;
                _btnToggle.Text = "Остановить";
                _txtUrl.Enabled = false;
            }
            catch (Exception ex)
            {
                _running = false;
                _btnToggle.Text = "Запустить";
                ShowInputError("Не удалось запустить приём: " + ex.Message);
            }
            finally
            {
                _btnToggle.Enabled = true;
            }
            UpdateUi();
        }

        private void StopStreaming()
        {
            if (_stopping) return;
            _stopping = true;
            _running = false;
            _btnToggle.Enabled = false;
            _btnToggle.Text = "Запустить";
            _txtUrl.Enabled = true;
            UpdateUi();
            // Engine.Stop waits for the receiver thread. Run it off the UI thread
            // so the window stays responsive when the network is slow.
            Task.Run(() => { _engine.Stop(); }).ContinueWith(delegate
            {
                try
                {
                    BeginInvoke(new Action(delegate
                    {
                        _stopping = false;
                        if (!IsDisposed)
                        {
                            _btnToggle.Enabled = true;
                            UpdateUi();
                        }
                    }));
                }
                catch
                {
                }
            });
        }

        private void ShowInputError(string message)
        {
            _lblStream.Text = message;
            _lblStream.ForeColor = Ui.DangerText;
            MessageBox.Show(this, message, "LAN Webcam", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        private void CheckCameraRegistration(bool installIfNeeded)
        {
            _cameraInstalled = VirtualCameraRegistration.IsRegisteredForThisCopy();
            _cameraError = null;
            if (!_cameraInstalled && installIfNeeded)
            {
                _cameraError = VirtualCameraRegistration.EnsureInstalledForCurrentUser();
                _cameraInstalled = _cameraError == null && VirtualCameraRegistration.IsRegisteredForThisCopy();
            }
            UpdateCameraButton();
        }

        private void UpdateCameraButton()
        {
            _btnCamera.Text = _cameraInstalled ? "Удалить регистрацию камеры" : "Установить камеру";
        }

        private void OnCameraButtonClick(object sender, EventArgs e)
        {
            if (_cameraInstalled)
            {
                string error = VirtualCameraRegistration.UninstallForCurrentUser();
                if (error == null)
                {
                    _cameraInstalled = false;
                    _cameraError = null;
                }
                else
                {
                    _cameraError = error;
                }
            }
            else
            {
                CheckCameraRegistration(true);
            }
            UpdateCameraButton();
            UpdateUi();
        }

        private void OnTimerTick(object sender, EventArgs e)
        {
            UpdateUi();
            PollScrcpy();
            _refreshCounter++;
            if (_refreshCounter >= 20) // ~4 seconds
            {
                _refreshCounter = 0;
                if (_tabs.SelectedIndex == 1) RefreshFileList();
            }
            if (_tabs.SelectedIndex == 2 && !_scrcpyActive)
            {
                _deviceCounter++;
                if (_deviceCounter >= 10) // ~2 seconds
                {
                    _deviceCounter = 0;
                    RefreshDevices();
                }
            }
        }

        private void UpdateUi()
        {
            Bitmap preview = _engine.TakePreview();
            if (preview != null)
            {
                Image old = _preview.Image;
                _preview.Image = preview;
                if (old != null) old.Dispose();
            }

            if (_running)
            {
                if (_engine.IsStreaming)
                {
                    string text = "В эфире: " + _engine.Width + "×" + _engine.Height;
                    if (_engine.Fps > 0) text += ", " + _engine.Fps + " кадр/с";
                    _lblStream.Text = text;
                    _lblStream.ForeColor = Ui.LiveText;
                    _statusPill.Text = "В эфире";
                    _statusPill.SetState(Ui.LiveBg, Ui.LiveText, Ui.LiveText);
                }
                else
                {
                    _lblStream.Text = _engine.StateText;
                    if (_engine.StateKind == 3)
                    {
                        _lblStream.ForeColor = Ui.DangerText;
                        _statusPill.Text = "Ошибка";
                        _statusPill.SetState(Ui.DangerBg, Ui.DangerText, Ui.DangerText);
                    }
                    else
                    {
                        _lblStream.ForeColor = Ui.StartText;
                        _statusPill.Text = "Запуск…";
                        _statusPill.SetState(Ui.StartBg, Ui.StartText, Ui.StartText);
                    }
                }
            }
            else
            {
                _lblStream.Text = "Не подключено";
                _lblStream.ForeColor = Ui.TextMuted;
                _statusPill.Text = "Остановлено";
                _statusPill.SetState(Ui.IdleBg, Ui.IdleText, Ui.IdleText);
            }

            if (_running)
            {
                _btnToggle.FillColor = Ui.StopBg;
                _btnToggle.HoverColor = Ui.StopHover;
                _btnToggle.TextColor = Ui.StopText;
                _btnToggle.BorderColor = Ui.Stroke;
            }
            else
            {
                _btnToggle.FillColor = Ui.Accent;
                _btnToggle.HoverColor = Ui.AccentHover;
                _btnToggle.TextColor = Ui.OnAccent;
                _btnToggle.BorderColor = Color.Empty;
            }
            _btnToggle.Invalidate();

            if (!_cameraInstalled)
            {
                _lblCamera.Text = string.IsNullOrEmpty(_cameraError)
                    ? "Виртуальная камера не установлена."
                    : _cameraError;
                _lblCamera.ForeColor = Ui.DangerText;
            }
            else if (_running && _engine.IsStreaming && _engine.VirtualCameraOpen)
            {
                _lblCamera.Text = "Виртуальная камера активна: выбранное приложение получает кадры.";
                _lblCamera.ForeColor = Ui.LiveText;
            }
            else if (_running && _engine.IsStreaming)
            {
                _lblCamera.Text = "Виртуальная камера установлена. Выберите «" +
                    VirtualCameraRegistration.FriendlyName + "» в Discord.";
                _lblCamera.ForeColor = Ui.TextSecondary;
            }
            else
            {
                _lblCamera.Text = "Виртуальная камера «" +
                    VirtualCameraRegistration.FriendlyName + "» установлена для этого пользователя.";
                _lblCamera.ForeColor = Ui.TextSecondary;
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (_timer != null) _timer.Stop();
            if (_timer != null) _timer.Dispose();
            _scrcpy.Dispose();
            _engine.Dispose();
            _fileServer.Dispose();
            if (_preview != null)
            {
                Image old = _preview.Image;
                _preview.Image = null;
                if (old != null) old.Dispose();
            }
            base.OnFormClosing(e);
        }
    }
}
