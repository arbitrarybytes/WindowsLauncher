using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace TaskbarGrouper
{
    // ==========================================
    // DATA MODELS
    // ==========================================
    public class AppShortcut
    {
        public string Name { get; set; } = string.Empty;
        public string Path { get; set; } = string.Empty;
        public string Arguments { get; set; } = string.Empty;
        public bool IsFolder { get; set; } = false;
    }

    public class GroupConfig
    {
        public string Id { get; set; } = Guid.NewGuid().ToString();
        public string Name { get; set; } = "New Group";
        public List<AppShortcut> Shortcuts { get; set; } = new List<AppShortcut>();
    }

    public class GlobalSettings
    {
        public double Opacity { get; set; } = 0.85;
        public double BlurRadius { get; set; } = 20.0;
        public bool UseDarkTheme { get; set; } = true;
    }

    // ==========================================
    // UTILITIES
    // ==========================================
    public static class WindowHelper
    {
        [DllImport("user32.dll")]
        public static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
        private const int SW_RESTORE = 9;

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr hWnd);

        public static void ActivateOrLaunch(AppShortcut app)
        {
            try
            {
                if (string.IsNullOrEmpty(app.Path)) return;

                if (app.IsFolder)
                {
                    Process.Start(new ProcessStartInfo { FileName = "explorer.exe", Arguments = app.Path, UseShellExecute = true });
                    return;
                }

                string procName = System.IO.Path.GetFileNameWithoutExtension(app.Path);
                var existing = Process.GetProcessesByName(procName)
                                      .FirstOrDefault(p => p.MainWindowHandle != IntPtr.Zero);

                if (existing != null)
                {
                    IntPtr handle = existing.MainWindowHandle;
                    if (IsIconic(handle)) ShowWindow(handle, SW_RESTORE);
                    SetForegroundWindow(handle);
                }
                else
                {
                    Process.Start(new ProcessStartInfo { FileName = app.Path, Arguments = app.Arguments, UseShellExecute = true });
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Error launching item: {ex.Message}");
            }
        }
    }

    // ==========================================
    // ICON HELPER (FIXED)
    // ==========================================
    public static class IconHelper
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct SHFILEINFO
        {
            public IntPtr hIcon;
            public int iIcon;
            public uint dwAttributes;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string szDisplayName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
            public string szTypeName;
        };

        [DllImport("shell32.dll")]
        public static extern IntPtr SHGetFileInfo(string pszPath, uint dwFileAttributes, ref SHFILEINFO psfi, uint cbFileInfo, uint uFlags);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool DestroyIcon(IntPtr hIcon);

        private const uint SHGFI_ICON = 0x100;
        private const uint SHGFI_LARGEICON = 0x0; 
        private const uint SHGFI_USEFILEATTRIBUTES = 0x10;

        private static Dictionary<string, ImageSource> _cache = new Dictionary<string, ImageSource>();

        public static ImageSource? GetIcon(string path, bool isFolder)
        {
            if (string.IsNullOrEmpty(path)) return null;
            if (_cache.ContainsKey(path)) return _cache[path];

            try
            {
                ImageSource? source = null;

                // 1. Try ExtractAssociatedIcon for EXEs/Links (Better resolution usually)
                if (!isFolder && (path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)))
                {
                    try 
                    {
                        // Note: We capture the BitmapSource INSIDE the using block before the icon handle is destroyed
                        using (var icon = System.Drawing.Icon.ExtractAssociatedIcon(path))
                        {
                            if (icon != null)
                            {
                                source = Imaging.CreateBitmapSourceFromHIcon(
                                    icon.Handle,
                                    Int32Rect.Empty,
                                    BitmapSizeOptions.FromEmptyOptions());
                            }
                        }
                    }
                    catch 
                    {
                        // Fallback to Shell if this fails
                    }
                }

                // 2. Fallback to Shell API (Folders, Files, or failed EXEs)
                if (source == null)
                {
                    SHFILEINFO shinfo = new SHFILEINFO();
                    SHGetFileInfo(path, 0, ref shinfo, (uint)Marshal.SizeOf(shinfo), SHGFI_ICON | SHGFI_LARGEICON);
                    
                    if (shinfo.hIcon != IntPtr.Zero)
                    {
                        source = Imaging.CreateBitmapSourceFromHIcon(
                            shinfo.hIcon,
                            Int32Rect.Empty,
                            BitmapSizeOptions.FromEmptyOptions());
                        
                        // IMPORTANT: Clean up the handle from Shell
                        DestroyIcon(shinfo.hIcon);
                    }
                }

                if (source != null)
                {
                    source.Freeze(); // Allow cross-thread access
                    _cache[path] = source;
                    return source;
                }
            }
            catch { }

            return null;
        }
    }

    // ==========================================
    // CORE APP LOGIC
    // ==========================================
    public class Program
    {
        [STAThread]
        public static void Main(string[] args)
        {
            try
            {
                var app = new Application();
                app.ShutdownMode = ShutdownMode.OnLastWindowClose;
                Directory.CreateDirectory(AppConfig.DataPath);

                AppConfig.LoadSettings();

                if (args.Contains("--config"))
                {
                    app.Run(new ConfigWindow());
                }
                else
                {
                    var groups = AppConfig.LoadAllGroups();
                    if (groups.Count == 0)
                    {
                        var res = MessageBox.Show("No groups found. Would you like to create one?", "Taskbar Grouper", MessageBoxButton.YesNo);
                        if (res == MessageBoxResult.Yes)
                            app.Run(new ConfigWindow());
                        else
                            app.Shutdown();
                    }
                    else
                    {
                        app.Run(new UnifiedLauncherWindow());
                    }
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Critical error: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }

    public static class AppConfig
    {
        public static string DataPath => System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TaskbarGrouper");
        public static GlobalSettings Settings { get; private set; } = new GlobalSettings();

        public static void LoadSettings()
        {
            string path = System.IO.Path.Combine(DataPath, "settings.json");
            if (File.Exists(path))
            {
                try { Settings = JsonSerializer.Deserialize<GlobalSettings>(File.ReadAllText(path)) ?? new GlobalSettings(); }
                catch { Settings = new GlobalSettings(); }
            }
        }

        public static void SaveSettings()
        {
            string json = JsonSerializer.Serialize(Settings);
            File.WriteAllText(System.IO.Path.Combine(DataPath, "settings.json"), json);
        }

        public static void SaveGroup(GroupConfig group)
        {
            string json = JsonSerializer.Serialize(group);
            File.WriteAllText(System.IO.Path.Combine(DataPath, $"{group.Id}.json"), json);
        }

        public static void DeleteGroup(string id)
        {
            string path = System.IO.Path.Combine(DataPath, $"{id}.json");
            if (File.Exists(path)) File.Delete(path);
        }

        public static List<GroupConfig> LoadAllGroups()
        {
            var list = new List<GroupConfig>();
            if (!Directory.Exists(DataPath)) return list;

            foreach (var file in Directory.GetFiles(DataPath, "*.json"))
            {
                if (System.IO.Path.GetFileName(file) == "settings.json") continue;

                try
                {
                    var g = JsonSerializer.Deserialize<GroupConfig>(File.ReadAllText(file));
                    if (g != null) list.Add(g);
                }
                catch { }
            }
            return list.OrderBy(x => x.Name).ToList();
        }

        public static void CreateMasterShortcut()
        {
            string exePath = Process.GetCurrentProcess().MainModule?.FileName ?? "";
            string workDir = System.IO.Path.GetDirectoryName(exePath) ?? "";
            string shortcutPath = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Desktop), "Taskbar Apps.lnk");
            
            string psScript = $@"
$WshShell = New-Object -comObject WScript.Shell
$Shortcut = $WshShell.CreateShortcut('{shortcutPath}')
$Shortcut.TargetPath = '{exePath}'
$Shortcut.WorkingDirectory = '{workDir}'
$Shortcut.WindowStyle = 1
$Shortcut.IconLocation = '{exePath},0'
$Shortcut.Save()";

            var startInfo = new ProcessStartInfo()
            {
                FileName = "powershell.exe",
                Arguments = $"-NoProfile -ExecutionPolicy Bypass -Command \"{psScript}\"",
                UseShellExecute = false,
                CreateNoWindow = true
            };
            Process.Start(startInfo);
            
            MessageBox.Show($"'Taskbar Apps' shortcut created on Desktop.\n\nPin this single icon to your taskbar to access ALL your groups.", "Success");
        }
    }

    // ==========================================
    // UI: UNIFIED LAUNCHER
    // ==========================================
    public class UnifiedLauncherWindow : Window
    {
        public UnifiedLauncherWindow()
        {
            this.Title = "Taskbar Apps";
            this.WindowStyle = WindowStyle.None;
            this.AllowsTransparency = true;
            this.Background = Brushes.Transparent;
            this.Topmost = true;
            this.ShowInTaskbar = false;
            this.ResizeMode = ResizeMode.NoResize;
            this.SizeToContent = SizeToContent.WidthAndHeight;
            this.WindowStartupLocation = WindowStartupLocation.Manual;
            this.Opacity = 0; 

            var bgColor = AppConfig.Settings.UseDarkTheme 
                ? Color.FromArgb((byte)(AppConfig.Settings.Opacity * 255), 20, 20, 20) 
                : Color.FromArgb((byte)(AppConfig.Settings.Opacity * 255), 240, 240, 240);
            
            var borderColor = AppConfig.Settings.UseDarkTheme
                ? Color.FromArgb(100, 255, 255, 255)
                : Color.FromArgb(100, 0, 0, 0);

            var mainBorder = new Border
            {
                CornerRadius = new CornerRadius(16),
                Background = new SolidColorBrush(bgColor), 
                BorderBrush = new SolidColorBrush(borderColor),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(20),
                Effect = new DropShadowEffect { BlurRadius = AppConfig.Settings.BlurRadius, ShadowDepth = 10, Opacity = 0.6, Color = Colors.Black },
                MinWidth = 300
            };

            var mainGrid = new Grid();
            mainGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            mainGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var headerPanel = new Grid { Margin = new Thickness(0, 0, 0, 15) };
            headerPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            headerPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var settingsBtn = new Button
            {
                Content = "⚙",
                Foreground = new SolidColorBrush(Color.FromRgb(150, 150, 150)),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                FontSize = 16,
                Cursor = Cursors.Hand,
                ToolTip = "Configure Groups"
            };
            settingsBtn.Click += (s, e) => {
                new ConfigWindow().Show();
                this.Close();
            };
            
            Grid.SetColumn(settingsBtn, 1);
            headerPanel.Children.Add(settingsBtn);
            mainGrid.Children.Add(headerPanel);

            var groups = AppConfig.LoadAllGroups();
            var groupsPanel = new WrapPanel 
            { 
                Orientation = Orientation.Horizontal, 
                MaxWidth = 1000,
                HorizontalAlignment = HorizontalAlignment.Center
            };

            foreach (var group in groups)
            {
                groupsPanel.Children.Add(CreateGroupCard(group));
            }

            Grid.SetRow(groupsPanel, 1);
            mainGrid.Children.Add(groupsPanel);

            mainBorder.Child = mainGrid;
            this.Content = mainBorder;

            this.Loaded += OnLoaded;
        }

        private Border CreateGroupCard(GroupConfig group)
        {
            var textColor = AppConfig.Settings.UseDarkTheme ? Color.FromRgb(200, 200, 200) : Color.FromRgb(60, 60, 60);
            var cardBg = AppConfig.Settings.UseDarkTheme 
                ? Color.FromArgb(40, 255, 255, 255) 
                : Color.FromArgb(40, 0, 0, 0);

            var cardBorder = new Border
            {
                Background = new SolidColorBrush(cardBg),
                CornerRadius = new CornerRadius(12),
                Margin = new Thickness(8),
                Padding = new Thickness(12),
                VerticalAlignment = VerticalAlignment.Top
            };

            var stack = new StackPanel();

            stack.Children.Add(new TextBlock
            {
                Text = group.Name.ToUpper(),
                Foreground = new SolidColorBrush(textColor),
                FontSize = 10,
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(2, 0, 0, 10)
            });

            var appGrid = new UniformGrid { Columns = 3, Rows = 0, VerticalAlignment = VerticalAlignment.Top };
            
            foreach (var app in group.Shortcuts)
            {
                appGrid.Children.Add(CreateAppButton(app));
            }
            
            stack.Children.Add(appGrid);
            cardBorder.Child = stack;
            return cardBorder;
        }

        private Button CreateAppButton(AppShortcut app)
        {
            var btn = new Button
            {
                Width = 64, Height = 74,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Margin = new Thickness(2),
                Cursor = Cursors.Hand,
                ToolTip = app.IsFolder ? $"Folder: {app.Path}" : app.Name
            };

            var sp = new StackPanel();
            
            var iconSource = IconHelper.GetIcon(app.Path, app.IsFolder);
            var img = new Image 
            { 
                Source = iconSource, 
                Width = 32, Height = 32, 
                Margin = new Thickness(0,0,0,5)
            };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            
            if (iconSource == null) 
            {
                img.Source = null;
                var brush = app.IsFolder ? Brushes.Goldenrod : Brushes.Gray;
                sp.Children.Add(new Rectangle { Fill=brush, Width=32, Height=32, RadiusX=4, RadiusY=4, Margin=new Thickness(0,0,0,5)});
            }
            else
            {
                sp.Children.Add(img);
            }

            var textColor = AppConfig.Settings.UseDarkTheme ? Brushes.White : Brushes.Black;

            sp.Children.Add(new TextBlock
            {
                Text = app.Name,
                FontSize = 10,
                Foreground = textColor,
                TextAlignment = TextAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 60
            });

            btn.Content = sp;
            btn.Click += (s, e) => {
                WindowHelper.ActivateOrLaunch(app);
                this.Close();
            };

            return btn;
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            PositionWindow();
            var anim = new System.Windows.Media.Animation.DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150));
            this.BeginAnimation(UIElement.OpacityProperty, anim);

            var helper = new WindowInteropHelper(this);
            WindowHelper.SetForegroundWindow(helper.Handle);
            this.Activate();
            this.Focus();

            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            timer.Tick += (ts, te) => 
            {
                timer.Stop();
                this.Deactivated += (ds, de) => this.Close();
            };
            timer.Start();
        }

        private void PositionWindow()
        {
            var mousePoint = System.Windows.Forms.Cursor.Position;
            var screen = System.Windows.Forms.Screen.FromPoint(mousePoint);
            var workingArea = screen.WorkingArea;

            var source = PresentationSource.FromVisual(this);
            double dpiX = 1.0; double dpiY = 1.0;
            if (source != null && source.CompositionTarget != null)
            {
                dpiX = source.CompositionTarget.TransformToDevice.M11;
                dpiY = source.CompositionTarget.TransformToDevice.M22;
            }

            double winW = this.ActualWidth * dpiX;
            double winH = this.ActualHeight * dpiY;

            double targetX = mousePoint.X - (winW / 2);
            double targetY = workingArea.Bottom - winH - 20;

            if (targetX < workingArea.Left + 10) targetX = workingArea.Left + 10;
            if (targetX + winW > workingArea.Right - 10) targetX = workingArea.Right - winW - 10;

            if (mousePoint.Y < workingArea.Top + (workingArea.Height / 2))
                targetY = workingArea.Top + 20;

            this.Left = targetX / dpiX;
            this.Top = targetY / dpiY;
        }
    }

    // ==========================================
    // UI: CONFIG WINDOW
    // ==========================================
    public class ConfigWindow : Window
    {
        private ListBox _groupsList;
        private TextBox _nameInput;
        private ListBox _appsList;
        private GroupConfig? _currentGroup;
        
        private Slider _opacitySlider;
        private Slider _blurSlider;
        private CheckBox _themeCheck;

        public ConfigWindow()
        {
            this.Title = "Taskbar Grouper Configuration (Pro)";
            this.Width = 950; this.Height = 650;
            this.Background = new SolidColorBrush(Color.FromRgb(32, 32, 32));
            this.Foreground = Brushes.White;
            this.WindowStartupLocation = WindowStartupLocation.CenterScreen;

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(280) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var sidebar = new StackPanel { Background = new SolidColorBrush(Color.FromRgb(45, 45, 48)) };
            
            var title = new TextBlock { Text = "GROUPS", Foreground = Brushes.Gray, Margin = new Thickness(10,15,10,5), FontWeight = FontWeights.Bold };
            sidebar.Children.Add(title);

            var newBtn = new Button { Content = "+ Create New Group", Height = 35, Margin = new Thickness(10), Background = new SolidColorBrush(Color.FromRgb(60,60,60)), Foreground = Brushes.White, BorderThickness = new Thickness(0) };
            newBtn.Click += (s, e) => CreateNewGroup();
            
            _groupsList = new ListBox { Background = Brushes.Transparent, BorderThickness = new Thickness(0), Foreground = Brushes.White, Margin = new Thickness(0,5,0,0) };
            _groupsList.SelectionChanged += GroupsList_SelectionChanged;

            var groupCm = new ContextMenu();
            var moveUpG = new MenuItem { Header = "Move Up" };
            moveUpG.Click += (s, e) => MoveGroup(-1);
            var moveDownG = new MenuItem { Header = "Move Down" };
            moveDownG.Click += (s, e) => MoveGroup(1);
            groupCm.Items.Add(moveUpG);
            groupCm.Items.Add(moveDownG);
            _groupsList.ContextMenu = groupCm;

            sidebar.Children.Add(newBtn);
            sidebar.Children.Add(_groupsList);
            
            var delGrpBtn = new Button { Content = "Delete Selected Group", Height = 30, Margin = new Thickness(10, 20, 10, 0), Background = Brushes.Transparent, Foreground = Brushes.IndianRed, BorderThickness = new Thickness(1), BorderBrush = Brushes.IndianRed };
            delGrpBtn.Click += (s, e) => {
                if (_currentGroup != null && MessageBox.Show($"Delete group '{_currentGroup.Name}'?", "Confirm", MessageBoxButton.YesNo) == MessageBoxResult.Yes) {
                    AppConfig.DeleteGroup(_currentGroup.Id);
                    CreateNewGroup();
                    RefreshList();
                }
            };
            sidebar.Children.Add(delGrpBtn);
            
            var visualTitle = new TextBlock { Text = "VISUAL SETTINGS", Foreground = Brushes.Gray, Margin = new Thickness(10,30,10,5), FontWeight = FontWeights.Bold };
            sidebar.Children.Add(visualTitle);

            var settingsPanel = new StackPanel { Margin = new Thickness(15) };
            
            settingsPanel.Children.Add(new TextBlock { Text = "Glass Opacity", Foreground = Brushes.White });
            _opacitySlider = new Slider { Minimum = 0.2, Maximum = 1.0, Value = AppConfig.Settings.Opacity, Margin = new Thickness(0,5,0,15) };
            _opacitySlider.ValueChanged += (s,e) => AppConfig.Settings.Opacity = _opacitySlider.Value;
            settingsPanel.Children.Add(_opacitySlider);

            settingsPanel.Children.Add(new TextBlock { Text = "Blur Strength", Foreground = Brushes.White });
            _blurSlider = new Slider { Minimum = 0, Maximum = 50, Value = AppConfig.Settings.BlurRadius, Margin = new Thickness(0,5,0,15) };
            _blurSlider.ValueChanged += (s,e) => AppConfig.Settings.BlurRadius = _blurSlider.Value;
            settingsPanel.Children.Add(_blurSlider);

            _themeCheck = new CheckBox { Content = "Dark Theme", IsChecked = AppConfig.Settings.UseDarkTheme, Foreground = Brushes.White };
            _themeCheck.Checked += (s,e) => AppConfig.Settings.UseDarkTheme = true;
            _themeCheck.Unchecked += (s,e) => AppConfig.Settings.UseDarkTheme = false;
            settingsPanel.Children.Add(_themeCheck);
            
            var saveSettingsBtn = new Button { Content = "Save Visuals", Height = 25, Margin = new Thickness(0,10,0,0) };
            saveSettingsBtn.Click += (s,e) => { AppConfig.SaveSettings(); MessageBox.Show("Visual settings saved."); };
            settingsPanel.Children.Add(saveSettingsBtn);

            sidebar.Children.Add(settingsPanel);

            Grid.SetColumn(sidebar, 0);
            grid.Children.Add(sidebar);

            var contentPanel = new StackPanel { Margin = new Thickness(40) };
            
            contentPanel.Children.Add(new TextBlock { Text = "Group Name", Foreground = Brushes.Gray, FontSize = 12 });
            _nameInput = new TextBox { Height = 35, Margin = new Thickness(0, 5, 0, 25), FontSize = 16, Padding = new Thickness(5), Background = new SolidColorBrush(Color.FromRgb(50,50,50)), Foreground = Brushes.White, BorderThickness = new Thickness(0) };
            _nameInput.TextChanged += (s, e) => { 
                if (_currentGroup != null) {
                    _currentGroup.Name = _nameInput.Text;
                    if (_groupsList.SelectedIndex >= 0)
                        ((ListBoxItem)_groupsList.Items[_groupsList.SelectedIndex]).Content = _nameInput.Text;
                }
            };
            contentPanel.Children.Add(_nameInput);

            contentPanel.Children.Add(new TextBlock { Text = "Items (Drag Apps, Files, or Folders here)", Foreground = Brushes.Gray, FontSize = 12 });
            _appsList = new ListBox { Height = 300, Margin = new Thickness(0, 5, 0, 20), Background = new SolidColorBrush(Color.FromRgb(40,40,40)), Foreground = Brushes.White, BorderThickness = new Thickness(0) };
            _appsList.AllowDrop = true;
            _appsList.Drop += AppsList_Drop;
            
            var cm = new ContextMenu();
            var delItem = new MenuItem { Header = "Remove Item" };
            delItem.Click += (s, e) => {
                if (_appsList.SelectedItem is ListBoxItem item && item.Tag is AppShortcut app && _currentGroup != null) {
                    _currentGroup.Shortcuts.Remove(app);
                    LoadGroupUI();
                }
            };
            var moveUpItem = new MenuItem { Header = "Move Up" };
            moveUpItem.Click += (s,e) => MoveApp(-1);
            var moveDownItem = new MenuItem { Header = "Move Down" };
            moveDownItem.Click += (s,e) => MoveApp(1);

            cm.Items.Add(moveUpItem);
            cm.Items.Add(moveDownItem);
            cm.Items.Add(new Separator());
            cm.Items.Add(delItem);
            _appsList.ContextMenu = cm;

            contentPanel.Children.Add(_appsList);

            var btnPanel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            
            var saveBtn = new Button { Content = "Save Group", Width = 150, Height = 40, Margin = new Thickness(0,0,15,0), Background = Brushes.DodgerBlue, Foreground = Brushes.White, FontWeight = FontWeights.Bold, BorderThickness = new Thickness(0) };
            saveBtn.Click += (s, e) => {
                if (_currentGroup != null) AppConfig.SaveGroup(_currentGroup);
                RefreshList();
                MessageBox.Show("Group Saved.");
            };

            var shortcutBtn = new Button { Content = "Create Taskbar Shortcut", Width = 180, Height = 40, Background = new SolidColorBrush(Color.FromRgb(60,60,60)), Foreground = Brushes.White, BorderThickness = new Thickness(0) };
            shortcutBtn.Click += (s, e) => {
                AppConfig.CreateMasterShortcut();
            };

            btnPanel.Children.Add(saveBtn);
            btnPanel.Children.Add(shortcutBtn);
            contentPanel.Children.Add(btnPanel);

            Grid.SetColumn(contentPanel, 1);
            grid.Children.Add(contentPanel);

            this.Content = grid;
            
            RefreshList();
            if (_groupsList.Items.Count > 0) _groupsList.SelectedIndex = 0;
            else CreateNewGroup();
        }

        private void MoveGroup(int direction)
        {
            MessageBox.Show("Group reordering requires a restart in this version to resort by name."); 
        }

        private void MoveApp(int direction)
        {
            if (_currentGroup == null || _appsList.SelectedIndex < 0) return;
            
            int oldIndex = _appsList.SelectedIndex;
            int newIndex = oldIndex + direction;

            if (newIndex >= 0 && newIndex < _currentGroup.Shortcuts.Count)
            {
                var item = _currentGroup.Shortcuts[oldIndex];
                _currentGroup.Shortcuts.RemoveAt(oldIndex);
                _currentGroup.Shortcuts.Insert(newIndex, item);
                LoadGroupUI();
                _appsList.SelectedIndex = newIndex;
            }
        }

        private void RefreshList()
        {
            _groupsList.Items.Clear();
            var groups = AppConfig.LoadAllGroups();
            foreach (var g in groups)
            {
                _groupsList.Items.Add(new ListBoxItem { Content = g.Name, Tag = g, Padding = new Thickness(10) });
            }
        }

        private void CreateNewGroup()
        {
            _currentGroup = new GroupConfig();
            _nameInput.Text = "New Group";
            _appsList.Items.Clear();
            _groupsList.UnselectAll();
        }

        private void GroupsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_groupsList.SelectedItem is ListBoxItem item && item.Tag is GroupConfig group)
            {
                _currentGroup = group;
                LoadGroupUI();
            }
        }

        private void LoadGroupUI()
        {
            if (_currentGroup == null) return;
            _nameInput.Text = _currentGroup.Name;
            _appsList.Items.Clear();
            foreach (var app in _currentGroup.Shortcuts)
            {
                _appsList.Items.Add(CreateAppListItem(app));
            }
        }

        private ListBoxItem CreateAppListItem(AppShortcut app)
        {
            var panel = new StackPanel { Orientation = Orientation.Horizontal, Height = 40 };
            
            var iconSource = IconHelper.GetIcon(app.Path, app.IsFolder);
            if (iconSource != null)
                panel.Children.Add(new Image { Source = iconSource, Width = 24, Height = 24, Margin = new Thickness(0,0,15,0) });
            else
            {
                var brush = app.IsFolder ? Brushes.Goldenrod : Brushes.Gray;
                panel.Children.Add(new Rectangle { Width = 24, Height = 24, Fill = brush, Margin = new Thickness(0,0,15,0) });
            }

            var type = app.IsFolder ? "[Folder]" : "";
            panel.Children.Add(new TextBlock { Text = $"{app.Name} {type}", VerticalAlignment = VerticalAlignment.Center });

            return new ListBoxItem { Content = panel, Tag = app };
        }

        private void AppsList_Drop(object sender, DragEventArgs e)
        {
            if (_currentGroup == null) { CreateNewGroup(); }

            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                string[] files = (string[])e.Data.GetData(DataFormats.FileDrop);
                foreach (var file in files)
                {
                    var name = System.IO.Path.GetFileNameWithoutExtension(file);
                    var isFolder = Directory.Exists(file);
                    if (isFolder) name = new DirectoryInfo(file).Name;

                    var newApp = new AppShortcut { Name = name, Path = file, IsFolder = isFolder };
                    
                    if (_currentGroup != null) 
                    {
                        _currentGroup.Shortcuts.Add(newApp);
                    }
                    _appsList.Items.Add(CreateAppListItem(newApp));
                }
            }
        }
    }
}