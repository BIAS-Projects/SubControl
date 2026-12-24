using CommunityToolkit.Mvvm.ComponentModel;
using SubControlMAUI.Models;
using System;
using System.Collections.Generic;
using System.Text;

namespace SubControlMAUI.Services
{
    public partial class ApplicationStateService : ObservableObject
    {

        public bool SysemTesting { get; set; } = false;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(IsNotConnected))]
        public partial bool IsConnected { get; set; } = false;

        public bool IsNotConnected => !IsConnected;

        [ObservableProperty]
        public partial string ConnectionStatus { get; set; } = "Disconnected";

        [ObservableProperty]
        public partial bool AllFeaturesEnabled { get; set; } = false;

        public List<Feature> Features = new List<Feature>()
        {
            new Feature {Name = Feature.RotatorName, IsFitted= false, IsCommPortOpen = false, IsEnabled = false },
            new Feature {Name = Feature.TOMInput, IsFitted= false, IsCommPortOpen = false, IsEnabled = false },
            new Feature {Name = Feature.TOMOutput, IsFitted= false, IsCommPortOpen = false, IsEnabled = false },
            new Feature {Name = Feature.TOMAHRS, IsFitted= false, IsCommPortOpen = false, IsEnabled = false },
            new Feature {Name = Feature.TOMGNSS, IsFitted= false, IsCommPortOpen = false, IsEnabled = false },
            new Feature {Name = Feature.TOMFLIR, IsFitted= false, IsCommPortOpen = false, IsEnabled = false },
            new Feature {Name = Feature.GpioUart0, IsFitted= false, IsCommPortOpen = false, IsEnabled = false },
            new Feature {Name = Feature.SliderName, IsFitted= false, IsCommPortOpen = false, IsEnabled = false },
            new Feature {Name = Feature.ClawName, IsFitted= false, IsCommPortOpen = false, IsEnabled = false },


    };


        public Feature? GetFeatureByName(string name)
        {
            foreach (Feature feature in Features)
            {
                if (feature.Name == name) return feature;
            }
            return null;
        }

        public bool UpdateFeature (Feature feature)
        {
            for(int i = 0; i < Features.Count; i++)
            {
                if (feature.Name.Equals(Features[i].Name))
                {
                    Features[i] = feature;
                    return true;
                }
            }
            return false;
        }

        public bool IsVideoCommPortOpen =>
    GetFeatureByName(Feature.TOMInput)?.IsCommPortOpen == true &&
    GetFeatureByName(Feature.TOMOutput)?.IsCommPortOpen == true;

        public bool IsVideoEnabled =>
            GetFeatureByName(Feature.TOMInput)?.IsEnabled == true;


        public bool IsRotatorEnabled =>
    GetFeatureByName(Feature.RotatorName)?.IsEnabled == true;

        public bool IsSliderEnabled =>
GetFeatureByName(Feature.SliderName)?.IsEnabled == true;

        public bool IsClawEnabled =>
GetFeatureByName(Feature.ClawName)?.IsEnabled == true;

        // Helper to set comm port state for both TOM ports atomically
        public void SetVideoCommPortOpen(bool isOpen)
        {
            var tomInput = GetFeatureByName(Feature.TOMInput);
            var tomOutput = GetFeatureByName(Feature.TOMOutput);

            if (tomInput is not null)
            {
                tomInput.IsCommPortOpen = isOpen;
                if (!isOpen) tomInput.IsEnabled = false;
                UpdateFeature(tomInput);
            }

            if (tomOutput is not null)
            {
                tomOutput.IsCommPortOpen = isOpen;
                if (!isOpen) tomOutput.IsEnabled = false;
                UpdateFeature(tomOutput);
            }
        }

        public void SetVideoEnabled(bool isEnabled)
        {
            var tomInput = GetFeatureByName(Feature.TOMInput);
            if (tomInput is not null)
            {
                tomInput.IsEnabled = isEnabled;
                UpdateFeature(tomInput);
            }
            OnPropertyChanged(nameof(IsVideoEnabled));  // ← notify bindings
        }

        public void SetRotatorEnabled(bool isEnabled)
        {
            var rotator = GetFeatureByName(Feature.RotatorName);
            if (rotator is not null)
            {
                rotator.IsEnabled = isEnabled;
                UpdateFeature(rotator);
            }
            OnPropertyChanged(nameof(IsRotatorEnabled));  // ← notify bindings
        }

        public void SetSliderEnabled(bool isEnabled)
        {
            var slider = GetFeatureByName(Feature.SliderName);
            if (slider is not null)
            {
                slider.IsEnabled = isEnabled;
                UpdateFeature(slider);
            }
            OnPropertyChanged(nameof(IsSliderEnabled));  // ← notify bindings
        }

        public void SetClawEnabled(bool isEnabled)
        {
            var claw = GetFeatureByName(Feature.ClawName);
            if (claw is not null)
            {
                claw.IsEnabled = isEnabled;
                UpdateFeature(claw);
            }
            OnPropertyChanged(nameof(IsClawEnabled));  // ← notify bindings
        }


        // Helper to set comm port state for both TOM ports atomically
        //public void SetVideoCommPortOpen(bool isOpen)
        //{
        //    var tomInput = GetFeatureByName(Feature.TOMInput);
        //    var tomOutput = GetFeatureByName(Feature.TOMOutput);

        //    if (tomInput is not null)
        //    {
        //        tomInput.IsCommPortOpen = isOpen;
        //        if (!isOpen) tomInput.IsEnabled = false;
        //        UpdateFeature(tomInput);
        //    }

        //    if (tomOutput is not null)
        //    {
        //        tomOutput.IsCommPortOpen = isOpen;
        //        if (!isOpen) tomOutput.IsEnabled = false;
        //        UpdateFeature(tomOutput);
        //    }
        //}

        //public void SetVideoEnabled(bool isEnabled)
        //{
        //    var tomInput = GetFeatureByName(Feature.TOMInput);
        //    if (tomInput is not null)
        //    {
        //        tomInput.IsEnabled = isEnabled;
        //        UpdateFeature(tomInput);
        //    }
        //    OnPropertyChanged(nameof(IsVideoEnabled));  // ← notify bindings
        //}

        //public void SetRotatorEnabled(bool isEnabled)
        //{
        //    var rotator = GetFeatureByName(Feature.RotatorName);
        //    if (rotator is not null)
        //    {
        //        rotator.IsEnabled = isEnabled;
        //        UpdateFeature(rotator);
        //    }
        //    OnPropertyChanged(nameof(IsRotatorEnabled));  // ← notify bindings
        //}

        //public void SetSliderFitted(bool isFitted)
        //{
        //    var slider = GetFeatureByName(Feature.SliderName);
        //    if (slider is not null)
        //    {
        //        slider.IsFitted = isFitted;
        //        UpdateFeature(slider);
        //    }
        //    OnPropertyChanged(nameof(IsSliderFlitted));  // ← notify bindings
        //}

        //public void SetClawEnabled(bool isEnabled)
        //{
        //    var claw = GetFeatureByName(Feature.ClawName);
        //    if (claw is not null)
        //    {
        //        claw.IsEnabled = isEnabled;
        //        UpdateFeature(claw);
        //    }
        //    OnPropertyChanged(nameof(IsClawEnabled));  // ← notify bindings
        //}


        public string SnapShotPath { get; set; } = "C:";

        public string ConfigScreenPassword { get; set; } = "BIAS";

        //  public bool RotatorBrakeEnabled { get; set; } = false;

        private bool _rotatorBrakeEnabled = false;
        public bool RotatorBrakeEnabled
        {
            get => _rotatorBrakeEnabled;
            set
            {
                _rotatorBrakeEnabled = value; // Put a breakpoint here (condition: value == true)
            }
        }

    }
}
