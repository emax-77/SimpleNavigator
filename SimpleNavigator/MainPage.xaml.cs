
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using SimpleNavigator.Localization;

namespace SimpleNavigator
{
    public class LocationData
    {
        public string? Name { get; set; }
        public double Latitude { get; set; }
        public double Longitude { get; set; }
    }

    public class SavedLocation : INotifyPropertyChanged
    {
        private string _name = "";
        private double _latitude;
        private double _longitude;

        public string Name
        {
            get => _name;
            set
            {
                _name = value;
                OnPropertyChanged(nameof(Name));
            }
        }

        public double Latitude
        {
            get => _latitude;
            set
            {
                _latitude = value;
                OnPropertyChanged(nameof(Latitude));
            }
        }

        public double Longitude
        {
            get => _longitude;
            set
            {
                _longitude = value;
                OnPropertyChanged(nameof(Longitude));
            }
        }

        public string Coordinates => string.Format(LocalizationResourceManager.Instance.CurrentCulture,
            LocalizationResourceManager.Instance["TargetLocationFormat"], Latitude, Longitude);
        public string DisplayText => $"{Name} ({Coordinates})";
        public void RefreshCoordinates() => OnPropertyChanged(nameof(Coordinates));

        public event PropertyChangedEventHandler? PropertyChanged;
        protected virtual void OnPropertyChanged(string propertyName)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
            if (propertyName is nameof(Latitude) or nameof(Longitude)) RefreshCoordinates();
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DisplayText)));
        }
    }

    public partial class MainPage : ContentPage
    {
        private sealed record LanguageOption(string Name, string CultureCode);

        private readonly CompassDial dial = new();
        private readonly ObservableCollection<SavedLocation> savedLocations = new();
        private Location? targetLocation;
        private Location? lastKnownLocation;
        private SavedLocation? selectedLocation;
        private double? heading;
        private bool isCompassActive;
        private IDispatcherTimer? gpsTimer;
        private bool isUpdatingLocation;
        private CancellationTokenSource? gpsCancellationTokenSource;
        private string gpsStatus = "GpsRetrieving";
        private string gpsError = "";
        private bool isUpdatingLanguage;
        private List<LanguageOption> languageOptions = [];
        private Picker LanguagePickerControl => this.FindByName<Picker>("LanguagePicker");

        public MainPage()
        {
            InitializeComponent();
            Dial.Drawable = dial;
            Places.ItemsSource = savedLocations;
            RefreshLanguagePicker();

            LoadSavedLocations();

            ApplyCulture();
        }

        protected override void OnAppearing()
        {
            base.OnAppearing();
            Application.Current!.RequestedThemeChanged += ThemeChanged;
            Compass.ReadingChanged += OnCompassChanged;
            Window.Resumed += OnWindowResumed;
            StartGpsUpdates();
            _ = UpdateGpsLocation();
        }

        protected override void OnDisappearing()
        {
            base.OnDisappearing();
            Application.Current!.RequestedThemeChanged -= ThemeChanged;
            Compass.ReadingChanged -= OnCompassChanged;
            Window.Resumed -= OnWindowResumed;
            StopGpsUpdates();
            StopNavigation();
            SaveLocationsToStorage();
        }

        private static string L(string key) => LocalizationResourceManager.Instance[key];

        private List<LanguageOption> BuildLanguageOptions() =>
        [
            new LanguageOption(L("LanguageEnglish"), "en-US"),
            new LanguageOption(L("LanguageSlovak"), "sk-SK")
        ];

        private void RefreshLanguagePicker()
        {
            isUpdatingLanguage = true;
            try
            {
                var current = (LanguagePickerControl.SelectedItem as LanguageOption)?.CultureCode
                              ?? LocalizationResourceManager.Instance.CurrentCulture.Name;

                languageOptions = BuildLanguageOptions();
                LanguagePickerControl.ItemsSource = languageOptions;
                LanguagePickerControl.SelectedItem = languageOptions.FirstOrDefault(l => l.CultureCode == current)
                                                     ?? languageOptions[0];
            }
            finally
            {
                isUpdatingLanguage = false;
            }
        }

        private void OnLanguageChanged(object sender, EventArgs e)
        {
            if (isUpdatingLanguage)
            {
                return;
            }

            if (LanguagePickerControl.SelectedItem is LanguageOption option)
            {
                LocalizationResourceManager.Instance.SetCulture(CultureInfo.GetCultureInfo(option.CultureCode));
                Preferences.Default.Set("AppCulture", option.CultureCode);
                RefreshLanguagePicker();
                ApplyCulture();
            }
        }

        private void ApplyCulture()
        {
            ThemePicker.ItemsSource = new[] { L("System"), L("Light"), L("Dark") };
            ThemePicker.SelectedIndex = Preferences.Default.Get("ThemeIndex", 0);
            foreach (var place in savedLocations) place.RefreshCoordinates();
            UpdateTargetLabel();
            UpdateGpsLabel();
            UpdateDistanceDisplay();
        }

        private void ThemeChanged(object? sender, AppThemeChangedEventArgs e) => Dial.Invalidate();

        private void OnThemeChanged(object sender, EventArgs e)
        {
            if (ThemePicker.SelectedIndex < 0) return;
            Preferences.Default.Set("ThemeIndex", ThemePicker.SelectedIndex);
            App.ApplyTheme();
            Dial.Invalidate();
        }

        private void OpenPlaces(object sender, EventArgs e)
        {
            Dashboard.IsVisible = false;
            PlacesPanel.IsVisible = true;
        }

        private void OpenSettings(object sender, EventArgs e)
        {
            Dashboard.IsVisible = false;
            SettingsPanel.IsVisible = true;
        }

        private void GoHome(object sender, EventArgs e)
        {
            PlacesPanel.IsVisible = SettingsPanel.IsVisible = false;
            Dashboard.IsVisible = true;
            Dial.Invalidate();
        }

        protected override bool OnBackButtonPressed()
        {
            if (Dashboard.IsVisible) return base.OnBackButtonPressed();
            GoHome(this, EventArgs.Empty);
            return true;
        }

        protected override void OnSizeAllocated(double width, double height)
        {
            base.OnSizeAllocated(width, height);
            if (Dial != null && height > 0)
                Dial.HeightRequest = Math.Clamp(height - 395, 205, 310);
        }

        private void UpdateTargetLabel()
        {
            TargetName.Text = selectedLocation?.Name ?? L("ChooseLocationTitle");
            TargetLocationLabel.Text = selectedLocation?.Coordinates;
            TargetLocationLabel.IsVisible = selectedLocation != null;
        }

        private static string Format(string key, params object[] values) =>
            string.Format(LocalizationResourceManager.Instance.CurrentCulture, L(key), values);

        private bool NeedsPermission => gpsStatus == "AllowLocation";
        private bool NeedsSettings => NeedsPermission || gpsStatus == "EnableGps";

        private void UpdateGpsLabel()
        {
            AccuracyLabel.Text = lastKnownLocation == null
                ? (gpsStatus == "GpsRetrieving" ? "GPS …" : L("GpsOff"))
                : lastKnownLocation.Accuracy is double accuracy ? $"GPS ± {accuracy:F0} m" : "GPS";
            GpsLabel.IsVisible = !NeedsSettings;
#if ANDROID
            LocationSettingsButton.IsVisible = NeedsSettings;
            if (NeedsSettings) LocationSettingsButton.Text = L(gpsStatus);
            PermissionHint.IsVisible = NeedsPermission;
            HeadingLabel.IsVisible = !LocationSettingsButton.IsVisible;
#endif
            GpsLabel.Text = lastKnownLocation == null ? Format(gpsStatus, gpsError)
                : Format("GpsCurrentFormat", lastKnownLocation.Latitude, lastKnownLocation.Longitude);
        }

        private void OnWindowResumed(object? sender, EventArgs e)
        {
            _ = UpdateGpsLocation();
        }

        private void OpenLocationSettings(object sender, EventArgs e)
        {
#if ANDROID
            ShowSettings(NeedsPermission);
#endif
        }

#if ANDROID
        private void ShowSettings(bool permissions)
        {
            try
            {
                if (permissions)
                {
                    AppInfo.Current.ShowSettingsUI();
                    return;
                }
                using var intent = new Android.Content.Intent(Android.Provider.Settings.ActionLocationSourceSettings);
                Platform.CurrentActivity!.StartActivity(intent);
            }
            catch (Exception ex) when (ex is Android.Content.ActivityNotFoundException or Java.Lang.SecurityException)
            {
                _ = DisplayAlert(L("Settings"), L(permissions ? "PermissionPath" : "LocationSettingsFallback"), L("OkButton"));
            }
        }

        private static async Task<bool> HasLocationPermission()
        {
            var status = await Permissions.CheckStatusAsync<Permissions.LocationWhenInUse>();
            // Ask once, never reopen the system prompt on every GPS timer tick.
            if (!Preferences.Default.Get("LocationPermissionAsked", false))
            {
                if (status != PermissionStatus.Granted && !Permissions.ShouldShowRationale<Permissions.LocationWhenInUse>())
                    status = await Permissions.RequestAsync<Permissions.LocationWhenInUse>();
                Preferences.Default.Set("LocationPermissionAsked", true);
            }
            return status == PermissionStatus.Granted;
        }
#endif

        private async Task UpdateGpsLocation()
        {
            if (isUpdatingLocation) return;

            isUpdatingLocation = true;
            try
            {
#if ANDROID
                if (!await HasLocationPermission())
                {
                    lastKnownLocation = null;
                    gpsStatus = "AllowLocation";
                    return;
                }
#endif
                gpsCancellationTokenSource = new CancellationTokenSource();
                var request = new GeolocationRequest(GeolocationAccuracy.Medium);

                var location = await Geolocation.Default.GetLocationAsync(request, gpsCancellationTokenSource.Token);

                gpsTimer!.Interval = TimeSpan.FromSeconds(location != null && lastKnownLocation != null &&
                    location.CalculateDistance(lastKnownLocation, DistanceUnits.Kilometers) > 0.005 ? 1 : 5);
                lastKnownLocation = location;
                gpsStatus = "GpsUnavailableWait";
            }
            catch (PermissionException)
            {
                lastKnownLocation = null;
                gpsStatus = "AllowLocation";
            }
            catch (FeatureNotEnabledException)
            {
                lastKnownLocation = null;
                gpsStatus = "EnableGps";
            }
            catch (OperationCanceledException)
            {
                lastKnownLocation = null;
                gpsStatus = "GpsUpdateCanceled";
            }
            catch (Exception ex)
            {
                lastKnownLocation = null;
                gpsStatus = "GpsUnavailableFormat";
                gpsError = ex.Message;
            }
            finally
            {
                isUpdatingLocation = false;
                gpsCancellationTokenSource?.Dispose();
                gpsCancellationTokenSource = null;
                UpdateGpsLabel();
                UpdateDistanceDisplay();
            }
        }

        private void StopGpsUpdates()
        {
            if (gpsTimer != null)
            {
                gpsCancellationTokenSource?.Cancel();
                gpsTimer.Stop();
            }
        }

        private void StartGpsUpdates()
        {
            if (gpsTimer == null)
            {
                gpsTimer = Dispatcher.CreateTimer();
                gpsTimer.Interval = TimeSpan.FromSeconds(5);
                gpsTimer.Tick += async (s, e) => await UpdateGpsLocation();
            }

            if (!gpsTimer.IsRunning)
            {
                gpsTimer.Start();
            }
        }

        private async void OnSaveLocationClicked(object sender, EventArgs e)
        {
            try
            {
#if ANDROID
                if (!await HasLocationPermission())
                {
                    if (await DisplayAlert(L("AllowLocation"), L("PermissionPath"), L("Settings"), L("CancelButton")))
                        ShowSettings(true);
                    return;
                }
#endif
                var request = new GeolocationRequest(GeolocationAccuracy.High);
                var location = await Geolocation.Default.GetLocationAsync(request);

                if (location != null)
                {
                    string name = await DisplayPromptAsync(
                        L("SaveLocationTitle"),
                        L("EnterNamePrompt"),
                        L("SaveButton"),
                        L("CancelButton"),
                        L("MyLocationDefault"));

                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        var savedLocation = new SavedLocation
                        {
                            Name = name.Trim(),
                            Latitude = location.Latitude,
                            Longitude = location.Longitude
                        };

                        savedLocations.Add(savedLocation);
                        SaveLocationsToStorage();

                        await DisplayAlert(
                            L("SuccessTitle"),
                            string.Format(CultureInfo.CurrentCulture, L("LocationSavedFormat"), name),
                            L("OkButton"));
                    }
                }
                else
                {
                    await DisplayAlert(L("ErrorTitle"), L("UnableGetGps"), L("OkButton"));
                }
            }
            catch (Exception ex)
            {
                await DisplayAlert(
                    L("ErrorTitle"),
                    string.Format(CultureInfo.CurrentCulture, L("SaveLocationErrorFormat"), ex.Message),
                    L("OkButton"));
            }
        }

        private async void OnAddManualLocationClicked(object sender, EventArgs e)
        {
            try
            {
                string name = await DisplayPromptAsync(
                    L("AddLocationTitle"),
                    L("EnterNamePrompt"),
                    L("NextButton"),
                    L("CancelButton"));

                if (string.IsNullOrWhiteSpace(name)) return;

                string latString = await DisplayPromptAsync(
                    L("AddLocationTitle"),
                    L("EnterLatitudePrompt"),
                    L("NextButton"),
                    L("CancelButton"),
                    "",
                    -1,
                    Keyboard.Default);

                if (string.IsNullOrWhiteSpace(latString)) return;

                string lonString = await DisplayPromptAsync(
                    L("AddLocationTitle"),
                    L("EnterLongitudePrompt"),
                    L("SaveButton"),
                    L("CancelButton"),
                    "",
                    -1,
                    Keyboard.Default);

                if (string.IsNullOrWhiteSpace(lonString)) return;

                if (TryParseCoordinate(latString, out double lat) && TryParseCoordinate(lonString, out double lon))
                {
                    if (lat >= -90 && lat <= 90 && lon >= -180 && lon <= 180)
                    {
                        var savedLocation = new SavedLocation
                        {
                            Name = name.Trim(),
                            Latitude = lat,
                            Longitude = lon
                        };

                        savedLocations.Add(savedLocation);
                        SaveLocationsToStorage();

                        await DisplayAlert(
                            L("SuccessTitle"),
                            string.Format(CultureInfo.CurrentCulture, L("LocationAddedFormat"), name),
                            L("OkButton"));
                    }
                    else
                    {
                        await DisplayAlert(L("ErrorTitle"), L("InvalidCoordinatesRange"), L("OkButton"));
                    }
                }
                else
                {
                    await DisplayAlert(L("ErrorTitle"), L("InvalidNumberFormat"), L("OkButton"));
                }
            }
            catch (Exception ex)
            {
                await DisplayAlert(
                    L("ErrorTitle"),
                    string.Format(CultureInfo.CurrentCulture, L("AddLocationErrorFormat"), ex.Message),
                    L("OkButton"));
            }
        }

        private void OnLocationSelected(object sender, EventArgs e)
        {
            if (sender is not Button { BindingContext: SavedLocation location }) return;
            if (selectedLocation != location) StopNavigation();
            selectedLocation = location;
            targetLocation = new Location(location.Latitude, location.Longitude);
            UpdateTargetLabel();
            UpdateDistanceDisplay();
            GoHome(sender, e);
        }

        private async void OnEditLocationClicked(object sender, EventArgs e)
        {
            if (sender is not Button { BindingContext: SavedLocation location }) return;

            var renameAction = L("ActionRename");
            var changeCoordinatesAction = L("ActionChangeCoordinates");
            var deleteAction = L("ActionDelete");

            string action = await DisplayActionSheet(
                string.Format(CultureInfo.CurrentCulture, L("EditLocationActionSheetTitle"), location.Name),
                L("CancelButton"),
                deleteAction,
                renameAction,
                changeCoordinatesAction);

            switch (action)
            {
                case var _ when action == renameAction:
                    await RenameLocation(location);
                    break;
                case var _ when action == changeCoordinatesAction:
                    await ChangeCoordinates(location);
                    break;
                case var _ when action == deleteAction:
                    await DeleteLocation(location);
                    break;
            }
        }

        private async Task RenameLocation(SavedLocation location)
        {
            string newName = await DisplayPromptAsync(
                L("RenameLocationTitle"),
                L("EnterNewNamePrompt"),
                L("SaveButton"),
                L("CancelButton"),
                location.Name);

            if (!string.IsNullOrWhiteSpace(newName) && newName.Trim() != location.Name)
            {
                location.Name = newName.Trim();
                UpdateTargetLabel();
                SaveLocationsToStorage();
                await DisplayAlert(L("SuccessTitle"), L("LocationRenamedSuccess"), L("OkButton"));
            }
        }

        private async Task ChangeCoordinates(SavedLocation location)
        {
            string latString = await DisplayPromptAsync(
                L("ChangeCoordinatesTitle"),
                L("EnterNewLatitudePrompt"),
                L("NextButton"),
                L("CancelButton"),
                location.Latitude.ToString("F6"),
                -1,
                Keyboard.Default);

            if (string.IsNullOrWhiteSpace(latString)) return;

            string lonString = await DisplayPromptAsync(
                L("ChangeCoordinatesTitle"),
                L("EnterNewLongitudePrompt"),
                L("SaveButton"),
                L("CancelButton"),
                location.Longitude.ToString("F6"),
                -1,
                Keyboard.Default);

            if (string.IsNullOrWhiteSpace(lonString)) return;

            if (TryParseCoordinate(latString, out double lat) && TryParseCoordinate(lonString, out double lon))
            {
                if (lat >= -90 && lat <= 90 && lon >= -180 && lon <= 180)
                {
                    location.Latitude = lat;
                    location.Longitude = lon;
                    SaveLocationsToStorage();

                    if (selectedLocation == location)
                    {
                        targetLocation = new Location(lat, lon);
                        UpdateTargetLabel();
                        UpdateDistanceDisplay();
                    }

                    await DisplayAlert(L("SuccessTitle"), L("CoordinatesUpdatedSuccess"), L("OkButton"));
                }
                else
                {
                    await DisplayAlert(L("ErrorTitle"), L("InvalidCoordinates"), L("OkButton"));
                }
            }
            else
            {
                await DisplayAlert(L("ErrorTitle"), L("InvalidNumberFormat"), L("OkButton"));
            }
        }

        private async Task DeleteLocation(SavedLocation location)
        {
            bool confirm = await DisplayAlert(
                L("DeleteLocationTitle"),
                string.Format(CultureInfo.CurrentCulture, L("DeleteLocationConfirmFormat"), location.Name),
                L("ActionDelete"),
                L("CancelButton"));

            if (confirm)
            {
                savedLocations.Remove(location);

                if (selectedLocation == location)
                {
                    selectedLocation = null;
                    targetLocation = null;
                    StopNavigation();
                    UpdateTargetLabel();
                }
                SaveLocationsToStorage();
                await DisplayAlert(L("SuccessTitle"), L("LocationDeletedSuccess"), L("OkButton"));
            }
        }

        private void StopNavigation()
        {
            if (isCompassActive) Compass.Stop();
            isCompassActive = false;
            heading = null;
            UpdateDistanceDisplay();
        }

        private async void OnShowDirectionClicked(object sender, EventArgs e)
        {
            if (targetLocation == null)
            {
                OpenPlaces(sender, e);
                return;
            }
            if (isCompassActive)
            {
                StopNavigation();
                return;
            }

            try
            {
                Compass.Start(SensorSpeed.UI);
                isCompassActive = true;
                UpdateDistanceDisplay();
            }
            catch (Exception ex)
            {
                StopNavigation();
                await DisplayAlert(L("NoCompass"), ex.Message, L("OkButton"));
            }
        }

        private void OnCompassChanged(object? sender, CompassChangedEventArgs e)
        {
            MainThread.BeginInvokeOnMainThread(() =>
            {
                if (!isCompassActive) return;
                double next = e.Reading.HeadingMagneticNorth;
                // Smooth across magnetic north using the shorter arc.
                if (heading is double previous)
                    next = (previous + 0.35 * ((next - previous + 540) % 360 - 180) + 360) % 360;
                heading = next;
                UpdateGuidance();
            });
        }

        private double GetBearing(Location currentLocation, Location targetLocation)
        {
            double lat1 = DegreesToRadians(currentLocation.Latitude);
            double lon1 = DegreesToRadians(currentLocation.Longitude);
            double lat2 = DegreesToRadians(targetLocation.Latitude);
            double lon2 = DegreesToRadians(targetLocation.Longitude);

            double deltaLon = lon2 - lon1;
            double x = Math.Sin(deltaLon) * Math.Cos(lat2);
            double y = Math.Cos(lat1) * Math.Sin(lat2) - Math.Sin(lat1) * Math.Cos(lat2) * Math.Cos(deltaLon);
            double bearing = Math.Atan2(x, y);

            return (RadiansToDegrees(bearing) + 360) % 360;
        }

        private double DegreesToRadians(double degrees) => degrees * (Math.PI / 180);
        private double RadiansToDegrees(double radians) => radians * (180 / Math.PI);

        private bool TryParseCoordinate(string input, out double result)
        {
            result = 0;
            if (string.IsNullOrWhiteSpace(input))
                return false;

            if (double.TryParse(input, NumberStyles.Float, LocalizationResourceManager.Instance.CurrentCulture, out result))
                return true;

            if (double.TryParse(input, NumberStyles.Float, CultureInfo.InvariantCulture, out result))
                return true;

            string normalizedInput = input.Replace(',', '.');
            if (double.TryParse(normalizedInput, NumberStyles.Float, CultureInfo.InvariantCulture, out result))
                return true;

            return false;
        }

        private void SaveLocationsToStorage()
        {
            try
            {
                var locationList = savedLocations.Select(loc => new LocationData
                {
                    Name = loc.Name,
                    Latitude = loc.Latitude,
                    Longitude = loc.Longitude
                }).ToList();

                string json = JsonSerializer.Serialize(locationList);
                Preferences.Default.Set("SavedLocations", json);

                string verification = Preferences.Default.Get("SavedLocations", "");
                bool success = verification == json;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error saving locations: {ex.Message}");
            }
        }

        private void LoadSavedLocations()
        {
            try
            {
                string json = Preferences.Default.Get("SavedLocations", "");

                if (!string.IsNullOrEmpty(json))
                {
                    var locationList = JsonSerializer.Deserialize<List<LocationData>>(json);
                    if (locationList != null)
                    {
                        savedLocations.Clear();
                        foreach (var item in locationList)
                        {
                            var savedLocation = new SavedLocation
                            {
                                Name = item.Name ?? "",
                                Latitude = item.Latitude,
                                Longitude = item.Longitude
                            };
                            savedLocations.Add(savedLocation);
                        }
                    }
                }
            }
            catch (Exception)
            {
                Preferences.Default.Remove("SavedLocations");
            }
        }

        private double? distanceMeters;
        private double bearing;

        private void UpdateDistanceDisplay()
        {
            StopButton.IsVisible = isCompassActive;
            NavigateButton.IsVisible = !isCompassActive;
            NavigateButton.Text = L(targetLocation == null ? "Places" : "StartNavigation");
            Guidance.IsVisible = targetLocation != null;
            distanceMeters = null;
            if (targetLocation != null && lastKnownLocation != null)
            {
                distanceMeters = lastKnownLocation.CalculateDistance(targetLocation, DistanceUnits.Kilometers) * 1000;
                bearing = GetBearing(lastKnownLocation, targetLocation);
            }
            DistanceLabel.Text = distanceMeters switch
            {
                null => L("DistanceNotAvailable"),
                < 1000 => Format("DistanceMetersFormat", distanceMeters.Value),
                _ => Format("DistanceKilometersFormat", distanceMeters.Value / 1000)
            };
            UpdateGuidance();
        }

        private void UpdateGuidance()
        {
            dial.Heading = heading ?? 0;
            dial.Turn = null;
            HeadingLabel.Text = NeedsSettings
                ? L(gpsStatus)
                : L(isCompassActive ? "CompassOn" : "CompassOff");
            if (lastKnownLocation == null)
                Guidance.Text = L(NeedsPermission ? "LocationDenied" : gpsStatus == "GpsRetrieving" ? gpsStatus : "GpsOff");
            else if (!isCompassActive)
                Guidance.Text = L("Ready");
            else if (heading == null)
                Guidance.Text = L("Waiting");
            else
            {
                double turn = (bearing - heading.Value + 540) % 360 - 180;
                HeadingLabel.Text = Format("Angles", Math.Round(heading.Value) % 360, Math.Round(bearing) % 360);
                if (distanceMeters < 10)
                    Guidance.Text = L("Near");
                else
                {
                    dial.Turn = turn;
                    Guidance.Text = Math.Abs(turn) < 5 ? L("Ahead")
                        : Format(turn > 0 ? "Right" : "Left", Math.Round(Math.Abs(turn)));
                }
            }
            Dial.Invalidate();
        }
    }
}
