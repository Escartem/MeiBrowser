using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.Platform.Storage;
using Core;

namespace GUI.Views
{
    public sealed record GameOption(string Name, Bitmap Icon, string Id);

    public partial class SetupView : UserControl
    {
        public event EventHandler<PackageSelection>? Confirmed;

        private string? selectedGame;
        private string? selectedServer;
        private string? selectedVersion;
        private string? selectedCategory;
        private string? selectedMode;
        private Dispatch? legacyCatalog;
        private CancellationTokenSource? legacyLookup;

        private string customSophonUrl = "";
        private string? currentPackageId;
        private string? currentPassword;
        private string? preDownloadPassword;

        public SetupView()
        {
            InitializeComponent();

            ModeCombo.ItemsSource = new[]
            {
                new ComboBoxItem() { Content = "Sophon" },
                new ComboBoxItem() { Content = "Scattered Files" }
            };
        }

        private bool IsPrivateBuild => PrivateBuildTab is { IsChecked: true };

        #region build type
        private void BuildType_Changed(object? sender, RoutedEventArgs e)
        {
            // Fires once during InitializeComponent, before the rest of the form exists
            if (PublicForm == null || PrivateForm == null) return;

            bool priv = IsPrivateBuild;

            PublicForm.IsVisible = !priv;
            PrivateForm.IsVisible = priv;

            ConfirmButton.IsEnabled = priv ? PrivateFieldsFilled() : selectedCategory != null;
        }

        private void PrivateField_TextChanged(object? sender, TextChangedEventArgs e)
        {
            // The boxes raise this while the form is still being built
            if (ConfirmButton == null || !IsPrivateBuild) return;

            ConfirmButton.IsEnabled = PrivateFieldsFilled();
        }

        private bool PrivateFieldsFilled() =>
            PrivateBoxes().All(box => !string.IsNullOrWhiteSpace(box.Text));

        private TextBox[] PrivateBoxes() =>
            new[] { MidBox, StokenBox, StuidBox, LauncherIdBox, DeviceIdBox, PlatAppBox };

        private PrivateBuildCredentials ReadCredentials() => new(
            (MidBox.Text ?? "").Trim(),
            (StokenBox.Text ?? "").Trim(),
            (StuidBox.Text ?? "").Trim(),
            (LauncherIdBox.Text ?? "").Trim(),
            (DeviceIdBox.Text ?? "").Trim(),
            (PlatAppBox.Text ?? "").Trim());
        #endregion

        private void ShowLoading(bool busy)
        {
            LoadingOverlay.IsVisible = busy;
            LoadingBar.IsIndeterminate = false;
            if (busy) Dispatcher.UIThread.Post(() => LoadingBar.IsIndeterminate = LoadingOverlay.IsVisible, DispatcherPriority.Loaded);
            if (busy) TaskbarProgress.Indeterminate();
            else TaskbarProgress.Clear();
        }

        private void CancelLegacyLookup()
        {
            if (legacyLookup == null) return;
            legacyLookup.Cancel();
            legacyLookup = null;
            ShowLoading(false);
        }

        private async Task LoadLegacyAsync<T>(Func<CancellationToken, Task<T>> load, Action<T> show, string error)
        {
            CancelLegacyLookup();
            using var request = new CancellationTokenSource();
            legacyLookup = request;
            ShowLoading(true);
            try
            {
                var result = await load(request.Token);
                if (!request.IsCancellationRequested) show(result);
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested) { }
            catch (Exception ex) { if (!request.IsCancellationRequested) Report(error, ex); }
            finally
            {
                if (legacyLookup == request)
                {
                    legacyLookup = null;
                    ShowLoading(false);
                }
            }
        }

        private void ResetGameCombo()
        {
            GameCombo.ItemsSource = null;
            var source = new List<GameOption>
            {
                new("Genshin Impact", Icons.HK4E, "hk4e"),
                new("Honkai: Star Rail", Icons.HKRPG, "hkrpg"),
                new("Zenless Zone Zero", Icons.NAP, "nap"),
                new("Petit Planet", Icons.HYG, "hyg"),
                // TODO: add hi3 support
            };

            if (selectedMode == "Sophon")
                source.Add(new("Custom Sophon URL", Icons.Custom, "custom"));

            GameCombo.ItemsSource = source;
        }

        #region mode selection
        private void ModeCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            selectedMode = (ModeCombo.SelectedItem as ComboBoxItem)?.Content?.ToString();
            CancelLegacyLookup();
            legacyCatalog = null;
            selectedCategory = null;
            bool legacy = selectedMode == "Scattered Files";
            Grid.SetRow(VersionTitle, legacy ? 2 : 3);
            Grid.SetRow(VersionCombo, legacy ? 2 : 3);
            Grid.SetRow(ServerTitle, legacy ? 3 : 2);
            Grid.SetRow(ServerCombo, legacy ? 3 : 2);
            ServerCombo.PlaceholderText = null;
            VersionCombo.PlaceholderText = null;
            ServerTitle.IsVisible = ServerCombo.IsVisible = true;
            CustomSophonTitle.IsVisible = CustomSophonUrl.IsVisible = CheckSophonButton.IsVisible = false;

            ResetGameCombo();
            GameCombo.IsEnabled = true;

            ServerCombo.IsEnabled = false;
            ServerCombo.ItemsSource = null;

            VersionCombo.IsEnabled = false;
            VersionCombo.ItemsSource = null;

            CategoryCombo.IsEnabled = false;
            CategoryCombo.ItemsSource = null;

            DiffMode.IsChecked = false;
            DiffMode.IsEnabled = false;

            ConfirmButton.IsEnabled = false;
        }

        private void ModeHelpButton_Click(object? sender, RoutedEventArgs e)
        {
            _ = ThemedDialog.Show(
                "Sophon mode is the new method to download files, it is better & faster.\n\nScattered files is the old method, while older it provides content such as full game zip, update zip, and files from versions earlier than when sophon was available, consider it the legacy mode.",
                "Mode Information", DialogButtons.OK, DialogIcon.Information);
        }
        #endregion

        #region game selection
        private async void GameCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (GameCombo.SelectedItem == null) return;
            selectedGame = ((GameOption)GameCombo.SelectedItem).Id;
            CancelLegacyLookup();
            legacyCatalog = null;
            selectedCategory = null;
            selectedServer = null;
            selectedVersion = null;

            ServerCombo.ItemsSource = null;
            VersionCombo.ItemsSource = null;
            ServerCombo.PlaceholderText = null;
            VersionCombo.PlaceholderText = null;
            ServerCombo.IsEnabled = false;
            VersionCombo.IsEnabled = false;
            CategoryCombo.IsEnabled = false;
            CategoryCombo.ItemsSource = null;
            DiffMode.IsChecked = false;
            DiffMode.IsEnabled = false;
            ConfirmButton.IsEnabled = false;

            CustomSophonTitle.IsVisible = false;
            CustomSophonUrl.IsVisible = false;
            CustomSophonUrl.Text = "";
            customSophonUrl = "";
            CheckSophonButton.IsVisible = false;

            ServerTitle.IsVisible = true;
            ServerCombo.IsVisible = true;

            if (selectedMode == "Sophon")
            {
                if (selectedGame == "custom")
                {
                    CustomSophonTitle.IsVisible = true;
                    CustomSophonUrl.IsVisible = true;
                    CheckSophonButton.IsVisible = true;

                    ServerTitle.IsVisible = false;
                    ServerCombo.IsVisible = false;
                }
                else
                {
                    ServerCombo.ItemsSource = Utils.GetSophonServers(selectedGame)
                        .Select(server => new ComboBoxItem { Content = server })
                        .ToArray();

                    VersionCombo.IsEnabled = false;
                }
                ServerCombo.IsEnabled = true;
            }
            else
            {
                await LoadLegacyAsync(ct => Dispatch.GetCatalogAsync(selectedGame, ct), catalog =>
                {
                    legacyCatalog = catalog;
                    var versions = catalog.Versions.ToArray();
                    VersionCombo.ItemsSource = versions;
                    VersionCombo.IsEnabled = versions.Length > 0;
                    VersionCombo.PlaceholderText = versions.Length == 0 ? "No legacy downloads found" : null;
                }, "Could not load the legacy versions for this game.");
            }
        }

        private async void CheckSophonButton_Click(object? sender, RoutedEventArgs e)
        {
            ShowLoading(true);

            try
            {
                customSophonUrl = (CustomSophonUrl.Text ?? "").Trim();
                var version = await Sophon.CheckBuild(customSophonUrl);
                VersionCombo.ItemsSource = null;
                VersionCombo.ItemsSource = new[] { version };
                VersionCombo.IsEnabled = true;

                CategoryCombo.ItemsSource = null;
                CategoryCombo.IsEnabled = false;

                ConfirmButton.IsEnabled = false;
            }
            catch
            {
                await ThemedDialog.Show("Failed to fetch sophon build from the provided URL. Make sure it is a /getBuild URL and try again.",
                    "Error", DialogButtons.OK, DialogIcon.Error);
            }
            finally
            {
                ShowLoading(false);
            }
        }
        #endregion

        #region server selection
        private async void ServerCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (ServerCombo.SelectedItem == null) return;
            selectedServer = (ServerCombo.SelectedItem as ComboBoxItem)?.Content?.ToString();

            if (selectedMode == "Scattered Files")
            {
                selectedCategory = null;
                CategoryCombo.ItemsSource = null;
                CategoryCombo.IsEnabled = false;
                ConfirmButton.IsEnabled = false;
                if (legacyCatalog is { } catalog && selectedVersion is { } version && selectedServer is { } channel)
                    await LoadLegacyAsync(ct => catalog.GetPackageOptionsAsync(version, ct, channel), options =>
                    {
                        CategoryCombo.ItemsSource = options.Select(o => new ComboBoxItem
                        {
                            Content = o.Package.Name, IsEnabled = o.IsAvailable, Tag = o.IsAvailable ? o.Package : null
                        }).ToArray();
                        CategoryCombo.IsEnabled = options.Count > 0;
                    }, "Could not check the legacy download URLs.");
                return;
            }

            VersionCombo.IsEnabled = false;
            CategoryCombo.IsEnabled = false;
            VersionCombo.ItemsSource = null;
            CategoryCombo.ItemsSource = null;
            DiffMode.IsChecked = false;
            DiffMode.IsEnabled = false;
            ConfirmButton.IsEnabled = false;

            currentPackageId = null;
            currentPassword = null;
            preDownloadPassword = null;

            ShowLoading(true);
            try
            {
                dynamic metaData = await Meta.GetVersions(selectedGame!, selectedServer!);
                var versions = (List<string>)metaData.Item1;
                currentPackageId = (string)metaData.Item2;
                currentPassword = (string)metaData.Item3;
                if ((string)metaData.Item4 != "")
                    preDownloadPassword = (string)metaData.Item4;

                VersionCombo.ItemsSource = versions;
                VersionCombo.IsEnabled = true;
            }
            catch (Exception ex)
            {
                Report("Could not load the versions for this server.", ex);
            }
            finally
            {
                ShowLoading(false);
            }
        }
        #endregion

        #region version selection
        private async void VersionCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (VersionCombo.SelectedItem == null) return;
            selectedVersion = VersionCombo.SelectedItem?.ToString();

            CategoryCombo.IsEnabled = false;
            CategoryCombo.ItemsSource = null;
            DiffMode.IsChecked = false;
            DiffMode.IsEnabled = false;
            ConfirmButton.IsEnabled = false;

            if (selectedMode == "Scattered Files")
            {
                CancelLegacyLookup();
                selectedServer = null;
                selectedCategory = null;
                var channels = legacyCatalog?.GetChannels(selectedVersion!)
                    .Select(channel => new ComboBoxItem { Content = channel }).ToArray() ?? [];
                ServerCombo.ItemsSource = channels;
                ServerCombo.IsEnabled = channels.Length > 0;
                ServerCombo.PlaceholderText = channels.Length == 0 ? "No recorded channels" : null;
                if (channels.Length == 1) ServerCombo.SelectedIndex = 0;
                return;
            }

            ComboBoxItem[] packageItems;

            ShowLoading(true);
            try
            {
                var password = currentPassword;
                if (selectedVersion!.EndsWith(" (pre-download)") && preDownloadPassword != null)
                {
                    password = preDownloadPassword;
                }
                var packages = selectedGame == "custom"
                    ? await Meta.GetCustomPackages(customSophonUrl)
                    : await Meta.GetPackages(selectedServer!, selectedVersion, currentPackageId!, password!);
                packageItems = packages.Select(p =>
                    new ComboBoxItem() { Content = $"{p[1]} - {p[2]}", Tag = p[0] }
                ).ToArray();

                CategoryCombo.ItemsSource = packageItems;
                CategoryCombo.IsEnabled = true;
            }
            catch (Exception ex)
            {
                Report("Could not load the packages for this version.", ex);
            }
            finally
            {
                ShowLoading(false);
            }
        }
        #endregion

        #region package selection
        private void CategoryCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            var tag = CategoryCombo.SelectedItem is ComboBoxItem { IsEnabled: true } item ? item.Tag : null;
            selectedCategory = tag is LegacyPackage package ? package.Id : tag as string;
            DiffMode.IsChecked = false;
            DiffMode.IsEnabled = false;

            // Emptying the list raises this event as well, need to handle it
            if (selectedCategory == null)
            {
                ConfirmButton.IsEnabled = false;
                return;
            }

            DiffMode.IsEnabled = selectedMode == "Sophon" && HasOlderVersion();
            ConfirmButton.IsEnabled = true;
        }

        private bool HasOlderVersion()
        {
            int index = VersionCombo.SelectedIndex;
            return index >= 0 && index + 1 < VersionCombo.Items.Count;
        }
        #endregion

        private async void Confirm_Click(object? sender, RoutedEventArgs e)
        {
            if (IsPrivateBuild)
            {
                await ConfirmPrivateAsync();
                return;
            }

            ConfirmPublic();
        }

        /// Hands the credentials to the private build lookup and, if it comes back with a build,
        /// pushes it through the same path the build file uses
        private async Task ConfirmPrivateAsync()
        {
            if (!PrivateFieldsFilled())
                return;

            ConfirmButton.IsEnabled = false;
            ShowLoading(true);

            try
            {
                string build = await PrivateBuild.GetBuildAsync(ReadCredentials());

                if (string.IsNullOrWhiteSpace(build))
                    throw new InvalidOperationException("The lookup returned an empty build.");

                OpenBuild(build);
            }
            catch (Exception ex)
            {
                Report("Could not fetch this private build.", ex);
            }
            finally
            {
                ShowLoading(false);
                ConfirmButton.IsEnabled = PrivateFieldsFilled();
            }
        }

        /// Opens a getBuildWithStokenLogin payload, wherever it came from
        private void OpenBuild(string buildJson)
        {
            // Built on its own so nothing leaks in from the hidden public form (diff mode, game, mode)
            Confirmed?.Invoke(this, new PackageSelection("", "", "", "", "Sophon", null, buildJson));
        }

        private void ConfirmPublic()
        {
            if (selectedCategory == null) return;
            string version = selectedMode == "Sophon" ? $"{selectedVersion}.0" : selectedVersion ?? "";
            string region = selectedGame == "custom" ? customSophonUrl : selectedServer ?? "";

            string? previousVersion = null;
            if (DiffMode.IsChecked == true && HasOlderVersion())
                previousVersion = VersionCombo.Items[VersionCombo.SelectedIndex + 1]?.ToString();

            Confirmed?.Invoke(this, new PackageSelection(
                selectedGame ?? "",
                region,
                version,
                selectedCategory,
                selectedMode ?? "Sophon",
                previousVersion,
                "") { LegacyPackage = (CategoryCombo.SelectedItem as ComboBoxItem)?.Tag as LegacyPackage });
        }

        private async void StokenFileButton_Click(object? sender, RoutedEventArgs e)
        {
            var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
            if (storage == null) return;

            var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Load getBuildWithStokenLogin",
                AllowMultiple = false,
                FileTypeFilter = new[]
                {
                    new FilePickerFileType("SToken Build") { Patterns = new[] { "getBuildWithStokenLogin.json" } },
                    new FilePickerFileType("JSON Files") { Patterns = new[] { "*.json" } }
                }
            });

            if (files.Count == 0)
                return;

            try
            {
                string json;
                await using (var stream = await files[0].OpenReadAsync())
                using (var reader = new StreamReader(stream))
                    json = await reader.ReadToEndAsync();

                if (string.IsNullOrWhiteSpace(json))
                {
                    await ThemedDialog.Show("That file is empty.", "Error",
                        DialogButtons.OK, DialogIcon.Warning);
                    return;
                }

                OpenBuild(json);
            }
            catch (Exception ex)
            {
                Report("Could not read that build file.", ex);
            }
        }

        private static void Report(string message, Exception ex)
        {
            Console.WriteLine($"{message}\n{ex}");
            _ = ThemedDialog.Show($"{message}\n\n{ex.Message}", "Error", DialogButtons.OK, DialogIcon.Error);
        }
    }
}
