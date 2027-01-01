using System;
using System.Drawing;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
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
        private Button _btnToggle;
        private Button _btnFind;
        private PictureBox _preview;
        private Label _lblStream;
        private Label _lblCamera;
        private Button _btnCamera;

        // Files tab controls
        private Label _lblServerStatus;
        private ListBox _lstUrls;
        private ListView _lvFiles;
        private Label _lblShareDir;

        private TabControl _tabs;
        private Timer _timer;
        private bool _running;
        private bool _cameraInstalled;
        private string _cameraError;
        private int _refreshCounter;

        public MainForm()
        {
            _pageBytes = LoadPageBytes();
            _shareDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "shared");
            _fileServer = new FileServer(_shareDir, 8080, _pageBytes);

            Text = "LAN Tools — файлы и камера";
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(600, 760);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            Font = new Font("Segoe UI", 9F);
            BackColor = Color.FromArgb(245, 247, 250);

            BuildTabs();
            BuildCameraTab();
            BuildFilesTab();

            string saved = SettingsStore.LoadUrl();
            if (saved.Length > 0) _txtUrl.Text = saved;

            CheckCameraRegistration(true);

            bool started = _fileServer.Start();
            UpdateFileServerStatus(started);

            _timer = new Timer();
            _timer.Interval = 200;
            _timer.Tick += OnTimerTick;
            _timer.Start();

            UpdateUi();
            RefreshFileList();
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

        private void BuildTabs()
        {
            _tabs = new TabControl();
            _tabs.Location = new Point(0, 0);
            _tabs.Size = new Size(600, 760);
            _tabs.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            TabPage filesTab = new TabPage("Файлы");
            TabPage cameraTab = new TabPage("Камера");
            _tabs.TabPages.Add(filesTab);
            _tabs.TabPages.Add(cameraTab);
            Controls.Add(_tabs);
        }

        private TabPage FilesTab { get { return _tabs.TabPages[0]; } }
        private TabPage CameraTab { get { return _tabs.TabPages[1]; } }

        private void BuildCameraTab()
        {
            TabPage tab = CameraTab;

            Label title = new Label();
            title.Text = "LAN Webcam — виртуальная камера";
            title.Font = new Font("Segoe UI", 16F, FontStyle.Bold);
            title.AutoSize = false;
            title.Location = new Point(20, 14);
            title.Size = new Size(540, 34);
            tab.Controls.Add(title);

            Label subtitle = new Label();
            subtitle.Text = "Поток с телефона для Discord, Zoom и других программ";
            subtitle.ForeColor = Color.DimGray;
            subtitle.AutoSize = false;
            subtitle.Location = new Point(20, 50);
            subtitle.Size = new Size(540, 20);
            tab.Controls.Add(subtitle);

            Label addressLabel = new Label();
            addressLabel.Text = "Адрес телефона:";
            addressLabel.AutoSize = false;
            addressLabel.Location = new Point(20, 84);
            addressLabel.Size = new Size(300, 18);
            tab.Controls.Add(addressLabel);

            _txtUrl = new TextBox();
            _txtUrl.Location = new Point(20, 104);
            _txtUrl.Size = new Size(250, 26);
            _txtUrl.KeyDown += OnUrlKeyDown;
            tab.Controls.Add(_txtUrl);

            _btnFind = new Button();
            _btnFind.Text = "Найти";
            _btnFind.Location = new Point(280, 102);
            _btnFind.Size = new Size(130, 30);
            _btnFind.Click += OnFindClick;
            tab.Controls.Add(_btnFind);

            _btnToggle = new Button();
            _btnToggle.Text = "Запустить";
            _btnToggle.Location = new Point(420, 102);
            _btnToggle.Size = new Size(140, 30);
            _btnToggle.Click += OnToggleClick;
            tab.Controls.Add(_btnToggle);

            Label hint = new Label();
            hint.Text = "Скопируйте адрес из приложения LAN Webcam на телефоне. Например: http://192.168.1.5:8080";
            hint.Font = new Font("Segoe UI", 8.25F);
            hint.ForeColor = Color.DimGray;
            hint.AutoSize = false;
            hint.Location = new Point(20, 136);
            hint.Size = new Size(540, 32);
            tab.Controls.Add(hint);

            _preview = new PictureBox();
            _preview.Location = new Point(20, 174);
            _preview.Size = new Size(540, 304);
            _preview.BackColor = Color.Black;
            _preview.BorderStyle = BorderStyle.FixedSingle;
            _preview.SizeMode = PictureBoxSizeMode.Zoom;
            tab.Controls.Add(_preview);

            _lblStream = new Label();
            _lblStream.Text = "Не подключено";
            _lblStream.Font = new Font("Segoe UI", 10F, FontStyle.Bold);
            _lblStream.AutoSize = false;
            _lblStream.AutoEllipsis = true;
            _lblStream.Location = new Point(20, 488);
            _lblStream.Size = new Size(540, 26);
            tab.Controls.Add(_lblStream);

            _lblCamera = new Label();
            _lblCamera.Text = "";
            _lblCamera.AutoSize = false;
            _lblCamera.Location = new Point(20, 520);
            _lblCamera.Size = new Size(540, 40);
            tab.Controls.Add(_lblCamera);

            Label help = new Label();
            help.Text =
                "Как подключить Discord:\r\n" +
                "1. Запустите трансляцию в приложении LAN Webcam на телефоне.\r\n" +
                "2. Введите адрес телефона и нажмите «Запустить».\r\n" +
                "3. В Discord выберите камеру «LAN Webcam Virtual Camera».\r\n" +
                "Если Discord не видит камеру, перезапустите его после первого запуска программы.";
            help.Font = new Font("Segoe UI", 8.5F);
            help.ForeColor = Color.DimGray;
            help.AutoSize = false;
            help.Location = new Point(20, 568);
            help.Size = new Size(540, 92);
            tab.Controls.Add(help);

            _btnCamera = new Button();
            _btnCamera.Text = "Установить камеру";
            _btnCamera.Location = new Point(20, 666);
            _btnCamera.Size = new Size(280, 28);
            _btnCamera.Click += OnCameraButtonClick;
            tab.Controls.Add(_btnCamera);
        }

        private void BuildFilesTab()
        {
            TabPage tab = FilesTab;

            Label title = new Label();
            title.Text = "LAN Share — передача файлов";
            title.Font = new Font("Segoe UI", 16F, FontStyle.Bold);
            title.AutoSize = false;
            title.Location = new Point(20, 14);
            title.Size = new Size(540, 34);
            tab.Controls.Add(title);

            Label subtitle = new Label();
            subtitle.Text = "Сервер для телефона: откройте адрес в браузере Android";
            subtitle.ForeColor = Color.DimGray;
            subtitle.AutoSize = false;
            subtitle.Location = new Point(20, 50);
            subtitle.Size = new Size(540, 20);
            tab.Controls.Add(subtitle);

            Label dirLabel = new Label();
            dirLabel.Text = "Папка обмена:";
            dirLabel.AutoSize = false;
            dirLabel.Location = new Point(20, 84);
            dirLabel.Size = new Size(120, 18);
            tab.Controls.Add(dirLabel);

            _lblShareDir = new Label();
            _lblShareDir.Text = _shareDir;
            _lblShareDir.AutoSize = false;
            _lblShareDir.Location = new Point(140, 84);
            _lblShareDir.Size = new Size(300, 18);
            _lblShareDir.AutoEllipsis = true;
            tab.Controls.Add(_lblShareDir);

            Button openDir = new Button();
            openDir.Text = "Открыть";
            openDir.Location = new Point(450, 80);
            openDir.Size = new Size(110, 26);
            openDir.Click += delegate { try { System.Diagnostics.Process.Start(_shareDir); } catch { } };
            tab.Controls.Add(openDir);

            _lblServerStatus = new Label();
            _lblServerStatus.Text = "";
            _lblServerStatus.AutoSize = false;
            _lblServerStatus.Location = new Point(20, 114);
            _lblServerStatus.Size = new Size(540, 20);
            tab.Controls.Add(_lblServerStatus);

            Label addrLabel = new Label();
            addrLabel.Text = "Адрес для телефона:";
            addrLabel.AutoSize = false;
            addrLabel.Location = new Point(20, 144);
            addrLabel.Size = new Size(160, 18);
            tab.Controls.Add(addrLabel);

            _lstUrls = new ListBox();
            _lstUrls.Location = new Point(20, 166);
            _lstUrls.Size = new Size(410, 60);
            tab.Controls.Add(_lstUrls);

            Button copyBtn = new Button();
            copyBtn.Text = "Копировать";
            copyBtn.Location = new Point(440, 166);
            copyBtn.Size = new Size(120, 28);
            copyBtn.Click += delegate
            {
                if (_lstUrls.Items.Count > 0)
                {
                    try { Clipboard.SetText(_lstUrls.Items[0].ToString()); } catch { }
                }
            };
            tab.Controls.Add(copyBtn);

            Label listLabel = new Label();
            listLabel.Text = "Файлы в общей папке:";
            listLabel.AutoSize = false;
            listLabel.Location = new Point(20, 240);
            listLabel.Size = new Size(200, 18);
            tab.Controls.Add(listLabel);

            Button refreshBtn = new Button();
            refreshBtn.Text = "Обновить";
            refreshBtn.Location = new Point(440, 236);
            refreshBtn.Size = new Size(120, 26);
            refreshBtn.Click += delegate { RefreshFileList(); };
            tab.Controls.Add(refreshBtn);

            _lvFiles = new ListView();
            _lvFiles.Location = new Point(20, 266);
            _lvFiles.Size = new Size(540, 360);
            _lvFiles.View = View.Details;
            _lvFiles.FullRowSelect = true;
            _lvFiles.GridLines = true;
            _lvFiles.Columns.Add("Имя", 300);
            _lvFiles.Columns.Add("Размер", 100);
            _lvFiles.Columns.Add("Дата", 120);
            tab.Controls.Add(_lvFiles);

            Button deleteBtn = new Button();
            deleteBtn.Text = "Удалить выбранный файл";
            deleteBtn.Location = new Point(20, 636);
            deleteBtn.Size = new Size(220, 28);
            deleteBtn.Click += OnDeleteSelectedFile;
            tab.Controls.Add(deleteBtn);

            Label help = new Label();
            help.Text = "Подключите телефон к той же сети Wi-Fi. На телефоне откройте адрес и отправляйте файлы. Файлы, положенные в папку обмена вручную, сразу видны на телефоне.";
            help.Font = new Font("Segoe UI", 8.5F);
            help.ForeColor = Color.DimGray;
            help.AutoSize = false;
            help.Location = new Point(20, 672);
            help.Size = new Size(540, 40);
            tab.Controls.Add(help);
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
                _lblServerStatus.ForeColor = Color.FromArgb(20, 120, 60);
            }
            else
            {
                _lblServerStatus.Text = "Не удалось запустить сервер на порту " + _fileServer.Port;
                _lblServerStatus.ForeColor = Color.FromArgb(180, 30, 30);
            }

            _lstUrls.Items.Clear();
            foreach (string url in GetUrls())
            {
                _lstUrls.Items.Add(url);
            }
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

        private void OnFindClick(object sender, EventArgs e)
        {
            _btnFind.Enabled = false;
            _lblStream.Text = "Поиск устройств...";
            _lblStream.ForeColor = SystemColors.ControlText;
            Task.Run(() =>
            {
                string found = null;
                object lockObj = new object();
                try
                {
                    string ownIp = GetLocalIp();
                    string prefix = ownIp.Substring(0, ownIp.LastIndexOf('.'));
                    var cts = new System.Threading.CancellationTokenSource();
                    try
                    {
                        System.Threading.Tasks.Parallel.For(1, 255, new ParallelOptions { MaxDegreeOfParallelism = 64, CancellationToken = cts.Token }, (i, state) =>
                        {
                            if (found != null) { state.Stop(); return; }
                            string target = prefix + "." + i;
                            if (target == ownIp) return;
                            for (int port = 8080; port <= 8090; port++)
                            {
                                if (found != null) return;
                                try
                                {
                                    var request = (HttpWebRequest)WebRequest.Create("http://" + target + ":" + port + "/status");
                                    request.Timeout = 300;
                                    request.ReadWriteTimeout = 300;
                                    using (var response = (HttpWebResponse)request.GetResponse())
                                    using (var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
                                    {
                                        string body = reader.ReadToEnd();
                                        if (body.Contains("\"state\"") || body.Contains("\"port\""))
                                        {
                                            lock (lockObj)
                                            {
                                                if (found == null) found = "http://" + target + ":" + port;
                                            }
                                            cts.Cancel();
                                            state.Stop();
                                            return;
                                        }
                                    }
                                }
                                catch
                                {
                                }
                            }
                        });
                    }
                    catch (OperationCanceledException)
                    {
                    }
                }
                catch
                {
                }

                this.Invoke(new Action(() =>
                {
                    if (!string.IsNullOrEmpty(found))
                    {
                        _txtUrl.Text = found;
                        _lblStream.Text = "Найдено: " + found;
                        _lblStream.ForeColor = Color.FromArgb(20, 120, 60);
                    }
                    else
                    {
                        _lblStream.Text = "Устройства не найдены";
                        _lblStream.ForeColor = Color.FromArgb(180, 30, 30);
                    }
                    _btnFind.Enabled = true;
                }));
            });
        }

        private string GetLocalIp()
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                foreach (var ip in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ip.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
                    {
                        string addr = ip.Address.ToString();
                        if (!addr.StartsWith("169.254.")) return addr;
                    }
                }
            }
            return "127.0.0.1";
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
            _engine.Stop();
            _running = false;
            _btnToggle.Text = "Запустить";
            _txtUrl.Enabled = true;
            UpdateUi();
        }

        private void ShowInputError(string message)
        {
            _lblStream.Text = message;
            _lblStream.ForeColor = Color.FromArgb(180, 30, 30);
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
            _refreshCounter++;
            if (_refreshCounter >= 20) // ~4 seconds
            {
                _refreshCounter = 0;
                if (_tabs.SelectedIndex == 0) RefreshFileList();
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
                    _lblStream.ForeColor = Color.FromArgb(20, 120, 60);
                }
                else
                {
                    _lblStream.Text = _engine.StateText;
                    _lblStream.ForeColor = _engine.StateKind == 3
                        ? Color.FromArgb(180, 30, 30)
                        : Color.FromArgb(160, 100, 0);
                }
            }
            else
            {
                _lblStream.Text = "Не подключено";
                _lblStream.ForeColor = SystemColors.ControlText;
            }

            if (!_cameraInstalled)
            {
                _lblCamera.Text = string.IsNullOrEmpty(_cameraError)
                    ? "Виртуальная камера не установлена."
                    : _cameraError;
                _lblCamera.ForeColor = Color.FromArgb(180, 30, 30);
            }
            else if (_running && _engine.IsStreaming && _engine.VirtualCameraOpen)
            {
                _lblCamera.Text = "Виртуальная камера активна: выбранное приложение получает кадры.";
                _lblCamera.ForeColor = Color.FromArgb(20, 120, 60);
            }
            else if (_running && _engine.IsStreaming)
            {
                _lblCamera.Text = "Виртуальная камера установлена. Выберите «" +
                    VirtualCameraRegistration.FriendlyName + "» в Discord.";
                _lblCamera.ForeColor = SystemColors.ControlText;
            }
            else
            {
                _lblCamera.Text = "Виртуальная камера «" +
                    VirtualCameraRegistration.FriendlyName + "» установлена для этого пользователя.";
                _lblCamera.ForeColor = SystemColors.ControlText;
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (_timer != null) _timer.Stop();
            if (_timer != null) _timer.Dispose();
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
