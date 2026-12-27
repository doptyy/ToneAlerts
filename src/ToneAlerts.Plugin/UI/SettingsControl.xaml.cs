using System;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using ToneAlerts.Core.Data;
using ToneAlerts.Core.Settings;
using Microsoft.Win32;

namespace ToneAlerts.Plugin.UI
{
    public partial class SettingsControl : UserControl
    {
        private readonly ToneAlertsPlugin _plugin;
        private readonly SettingsViewModel _viewModel;
        private readonly DispatcherTimer _liveTimer;
        private readonly DispatcherTimer _presetStatusTimer;
        private volatile bool _pendingUpshiftStatsRefresh;
        private string _lastPresetDirectory = string.Empty;

        public SettingsControl(ToneAlertsPlugin plugin)
        {
            InitializeComponent();
            _plugin = plugin;
            _viewModel = new SettingsViewModel(plugin);
            DataContext = _viewModel;

            _liveTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(200)
            };
            _liveTimer.Tick += OnLiveTimerTick;

            _presetStatusTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(4)
            };
            _presetStatusTimer.Tick += (s, e) =>
            {
                _presetStatusTimer.Stop();
                _viewModel.PresetStatusMessage = string.Empty;
            };

            Loaded += OnLoaded;
            Unloaded += OnUnloaded;
            IsVisibleChanged += OnIsVisibleChanged;
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            _plugin.GearRatioAutoLearned += OnGearRatioAutoLearned;
            _plugin.ActiveCarProfileChanged += OnActiveCarProfileChanged;
            _plugin.UpshiftStatsUpdated += OnUpshiftStatsUpdated;
            _viewModel.AttachAlertListeners();
            UpdateLiveTimerState();
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            _plugin.GearRatioAutoLearned -= OnGearRatioAutoLearned;
            _plugin.ActiveCarProfileChanged -= OnActiveCarProfileChanged;
            _plugin.UpshiftStatsUpdated -= OnUpshiftStatsUpdated;
            _viewModel.DetachAlertListeners();
            _liveTimer.Stop();
            _presetStatusTimer.Stop();
        }

        private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            UpdateLiveTimerState();
        }

        private void OnLiveTimerTick(object sender, EventArgs e)
        {
            _viewModel.UpdateLiveTelemetry();
            FlushPendingStatsIfCarTabVisible();
        }

        private void MainTabControl_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!ReferenceEquals(e.OriginalSource, MainTabControl))
            {
                return;
            }

            FlushPendingStatsIfCarTabVisible();
        }

        private void FlushPendingStatsIfCarTabVisible()
        {
            if (_pendingUpshiftStatsRefresh && IsLoaded && IsVisible && CarTabItem != null && CarTabItem.IsSelected)
            {
                _pendingUpshiftStatsRefresh = false;
                _viewModel.RefreshUpshiftAnalysis();
            }
        }

        private void UpdateLiveTimerState()
        {
            if (IsLoaded && IsVisible)
            {
                _viewModel.UpdateLiveTelemetry();
                FlushPendingStatsIfCarTabVisible();
                _liveTimer.Start();
            }
            else
            {
                _liveTimer.Stop();
            }
        }

        private void OnGearRatioAutoLearned(string carId, int gear, double ratio)
        {
            Dispatcher.BeginInvoke(
                new Action(() => _viewModel.ApplyAutoLearnedRatio(carId, gear, ratio)),
                DispatcherPriority.Background);
        }

        private void OnActiveCarProfileChanged(string carId, CarDataProfile profile)
        {
            Dispatcher.BeginInvoke(
                new Action(() => _viewModel.OnActiveCarChanged(carId, profile)),
                DispatcherPriority.Background);
        }

        private void OnUpshiftStatsUpdated(string carId)
        {
            // Zero-allocation cross-thread flag: picked up at <=5 Hz by _liveTimer only when
            // SettingsControl is visible and the Car tab is actively selected.
            _pendingUpshiftStatsRefresh = true;
        }

        private static void CommitFocusedTextBox()
        {
            if (Keyboard.FocusedElement is TextBox focusedTextBox)
            {
                BindingExpression binding = focusedTextBox.GetBindingExpression(TextBox.TextProperty);
                binding?.UpdateSource();
                binding?.UpdateTarget();
            }
        }

        private void BeepCount_Click(object sender, RoutedEventArgs e)
        {
            if (sender is ToggleButton btn &&
                btn.DataContext is AudioAlertConfig audioCfg &&
                int.TryParse(btn.Tag as string, NumberStyles.Integer, CultureInfo.InvariantCulture, out int count))
            {
                CommitFocusedTextBox();
                audioCfg.SetBeepCountInteractive(count);
                btn.GetBindingExpression(ToggleButton.IsCheckedProperty)?.UpdateTarget();
            }
        }

        private void NumericOrPitchTextBox_LostFocus(object sender, RoutedEventArgs e)
        {
            if (sender is TextBox tb)
            {
                BindingExpression binding = tb.GetBindingExpression(TextBox.TextProperty);
                binding?.UpdateSource();
                binding?.UpdateTarget();
            }
        }

        private void PitchOrGapTextBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && sender is TextBox tb)
            {
                BindingExpression binding = tb.GetBindingExpression(TextBox.TextProperty);
                binding?.UpdateSource();
                binding?.UpdateTarget();
                tb.CaretIndex = tb.Text.Length;
                e.Handled = true;
            }
        }

        private void UserControl_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && Keyboard.FocusedElement is TextBox focusedTextBox)
            {
                focusedTextBox.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
                _viewModel?.SaveCarScalarSettings();
            }
        }

        private void ApplySave_Click(object sender, RoutedEventArgs e)
        {
            CommitFocusedTextBox();
            GearDataGrid?.CommitEdit(DataGridEditingUnit.Cell, true);
            GearDataGrid?.CommitEdit(DataGridEditingUnit.Row, true);
            _viewModel.ApplyAndSave();
        }

        private void ExportPreset_Click(object sender, RoutedEventArgs e)
        {
            CommitFocusedTextBox();
            var dialog = new SaveFileDialog
            {
                Filter = "Tone Alerts Preset (*.json)|*.json|All Files (*.*)|*.*",
                DefaultExt = ".json",
                FileName = "tone-alerts-preset.json",
                Title = "Export Tone Alerts Preset"
            };
            if (!string.IsNullOrEmpty(_lastPresetDirectory) && Directory.Exists(_lastPresetDirectory))
            {
                dialog.InitialDirectory = _lastPresetDirectory;
            }

            if (dialog.ShowDialog() != true)
            {
                return;
            }

            _lastPresetDirectory = Path.GetDirectoryName(dialog.FileName) ?? string.Empty;
            if (_viewModel.ExportPreset(dialog.FileName, out string error))
            {
                RestartPresetStatusTimer();
            }
            else if (!string.IsNullOrEmpty(error))
            {
                MessageBox.Show(error, "Export Preset", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void ImportPreset_Click(object sender, RoutedEventArgs e)
        {
            CommitFocusedTextBox();
            var dialog = new OpenFileDialog
            {
                Filter = "Tone Alerts Preset (*.json)|*.json|All Files (*.*)|*.*",
                Title = "Import Tone Alerts Preset"
            };
            if (!string.IsNullOrEmpty(_lastPresetDirectory) && Directory.Exists(_lastPresetDirectory))
            {
                dialog.InitialDirectory = _lastPresetDirectory;
            }

            if (dialog.ShowDialog() != true)
            {
                return;
            }

            _lastPresetDirectory = Path.GetDirectoryName(dialog.FileName) ?? string.Empty;
            if (_viewModel.ImportPreset(dialog.FileName, out string error))
            {
                RestartPresetStatusTimer();
            }
            else if (!string.IsNullOrEmpty(error))
            {
                MessageBox.Show(error, "Import Preset", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void RestartPresetStatusTimer()
        {
            _presetStatusTimer.Stop();
            _presetStatusTimer.Start();
        }

        private async void SyncGitHub_Click(object sender, RoutedEventArgs e)
        {
            await _viewModel.SyncIRacingDataAsync();
        }

        private void BrowseFolder_Click(object sender, RoutedEventArgs e)
        {
            using (var dialog = new System.Windows.Forms.FolderBrowserDialog())
            {
                dialog.SelectedPath = _viewModel.Settings.LocalDataFolder;
                if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                {
                    _viewModel.Settings.LocalDataFolder = dialog.SelectedPath;
                    _viewModel.ApplyAndSave();
                    _viewModel.RefreshCarList();
                }
            }
        }

        private void RefreshDevices_Click(object sender, RoutedEventArgs e)
        {
            _viewModel.RefreshAudioDevices();
        }

        private void ResetAudioDriver_Click(object sender, RoutedEventArgs e)
        {
            _viewModel.ResetAudioDriver();
            RestartPresetStatusTimer();
        }

        private void TestUpshift_Click(object sender, RoutedEventArgs e)
        {
            CommitFocusedTextBox();
            _viewModel.TestUpshiftSound();
        }

        private void TestDownshift_Click(object sender, RoutedEventArgs e)
        {
            CommitFocusedTextBox();
            _viewModel.TestDownshiftSound();
        }

        private void TestSelectedAlert_Click(object sender, RoutedEventArgs e)
        {
            CommitFocusedTextBox();
            _viewModel.TestSelectedAdditionalAlert();
        }

        private void BrowseWav_Click(object sender, RoutedEventArgs e)
        {
            if (!((sender as FrameworkElement)?.DataContext is AudioAlertConfig audioCfg))
            {
                return;
            }

            string path = PickWavFile();
            if (!string.IsNullOrEmpty(path))
            {
                audioCfg.WavFilePath = path;
                _viewModel.ApplyAndSave();
            }
        }

        private void ClearWav_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is AudioAlertConfig audioCfg)
            {
                _viewModel.ClearWav(audioCfg);
            }
        }

        private void SelectActiveCar_Click(object sender, RoutedEventArgs e)
        {
            _viewModel.SelectCurrentLiveCar();
        }

        private void ClearRatios_Click(object sender, RoutedEventArgs e)
        {
            _viewModel.ClearSelectedCarRatios();
        }

        private void ApplyOverallUpshiftOffset_Click(object sender, RoutedEventArgs e)
        {
            CommitFocusedTextBox();
            _viewModel.ApplyOverallUpshiftOffset();
        }

        private void ApplyOptimalUpshifts_Click(object sender, RoutedEventArgs e)
        {
            CommitFocusedTextBox();
            _viewModel.ApplyOptimalUpshiftSettings();
        }

        private void ClearUpshiftStats_Click(object sender, RoutedEventArgs e)
        {
            _viewModel.ClearSelectedCarUpshiftStats();
        }

        private void ResetCar_Click(object sender, RoutedEventArgs e)
        {
            _viewModel.ResetSelectedCarToDefaults();
        }

        private void RecalcCar_LostFocus(object sender, RoutedEventArgs e)
        {
            if (!IsLoaded || _viewModel == null)
            {
                return;
            }

            (sender as TextBox)?.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
            _viewModel.SaveCarScalarSettings();
        }

        private void RecalcCar_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!IsLoaded || _viewModel == null || e.RemovedItems.Count == 0)
            {
                return;
            }

            _viewModel.SaveCarScalarSettings();
        }

        private void GearGrid_CellEditEnding(object sender, DataGridCellEditEndingEventArgs e)
        {
            if (e.EditAction == DataGridEditAction.Cancel)
            {
                return;
            }

            Dispatcher.BeginInvoke(
                new Action(() => _viewModel.CommitGearRowsToConfig()),
                DispatcherPriority.Background);
        }

        private void DataGrid_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (e.Handled || !(sender is UIElement element))
            {
                return;
            }

            e.Handled = true;
            var args = new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
            {
                RoutedEvent = UIElement.MouseWheelEvent,
                Source = sender
            };

            if (LogicalTreeHelper.GetParent(element) is UIElement parent)
            {
                parent.RaiseEvent(args);
            }
        }

        private static string PickWavFile()
        {
            var dialog = new OpenFileDialog
            {
                Filter = "WAV Audio Files (*.wav)|*.wav|All Files (*.*)|*.*",
                Title = "Select Shift Alert WAV File"
            };
            return dialog.ShowDialog() == true ? dialog.FileName : null;
        }
    }
}
