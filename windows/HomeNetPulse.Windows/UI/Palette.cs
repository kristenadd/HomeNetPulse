using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;

namespace HomeNetPulse.UI
{
    /// Segoe Fluent Icons (Windows 11) / Segoe MDL2 Assets (Windows 10) code points standing in for the
    /// Mac app's SF Symbols.
    public static class Glyph
    {
        public const string Globe = "", Gateway = "", Router = "", Extender = "", Extenders = "";
        public const string Devices = "", History = "", Refresh = "", Clipboard = "", Copy = "";
        public const string Settings = "", Check = "", CheckFill = "", ErrorFill = "", Warning = "";
        public const string Question = "", Shield = "", ShieldAlert = "", Clock = "", Speed = "";
        public const string Antenna = "", Book = "", Beacon = "", Cable = "", Network = "";
        public const string Table = "", Braces = "", Info = "", Sliders = "", OpenExternal = "";
        public const string Sidebar = "", ChevronRight = "", ChevronDown = "", Close = "", Restart = "";
        public const string Trash = "", Add = "", Key = "", Location = "", WiFi = "", WiFiOff = "";
        public const string Person = "", Printer = "", TV = "", Tablet = "", Laptop = "", Speaker = "";
        public const string Home = "", Drive = "", Power = "";

        public static string ForHealth(Health h) => h switch
        {
            Health.Good => CheckFill,
            Health.Degraded => Warning,
            Health.Down => ErrorFill,
            _ => Question,
        };
    }

    /// The app's colours, for light and dark mode. Similar to the macOS system colours the Mac app uses.
    public static class Palette
    {
        public static bool Dark { get; private set; }

        public static Color WindowBg, CardBg, InsetBg, Text, Secondary, Tertiary, Separator, CardBorder, Accent, Green, Orange, Red, Gray, ControlBg, ControlBorder, ControlHover, Hover;

        public static readonly FontFamily UIFont = new FontFamily("Segoe UI Variable Text, Segoe UI");
        public static readonly FontFamily DisplayFont = new FontFamily("Segoe UI Variable Display, Segoe UI");
        public static readonly FontFamily MonoFont = new FontFamily("Cascadia Mono, Consolas");
        public static readonly FontFamily IconFont = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");

        public static void Apply(bool dark)
        {
            Dark = dark;
            if (dark)
            {
                WindowBg = Hex("#1E1E1E"); CardBg = Hex("#2A2A2A"); InsetBg = Hex("#323232");
                Text = Hex("#F2F2F2"); Secondary = Hex("#A1A1A6"); Tertiary = Hex("#6C6C70");
                Separator = Hex("#3D3D40"); CardBorder = Hex("#3A3A3C");
                Accent = Hex("#0A84FF"); Green = Hex("#30D158"); Orange = Hex("#FF9F0A"); Red = Hex("#FF453A"); Gray = Hex("#8E8E93");
                ControlBg = Hex("#3A3A3C"); ControlBorder = Hex("#4A4A4D"); ControlHover = Hex("#46464A"); Hover = Color.FromArgb(0x14, 255, 255, 255);
            }
            else
            {
                WindowBg = Hex("#F0F0F2"); CardBg = Hex("#FAFAFA"); InsetBg = Hex("#FFFFFF");
                Text = Hex("#1D1D1F"); Secondary = Hex("#6E6E73"); Tertiary = Hex("#AEAEB2");
                Separator = Hex("#E3E3E6"); CardBorder = Hex("#DCDCE0");
                Accent = Hex("#007AFF"); Green = Hex("#28A745"); Orange = Hex("#F08A00"); Red = Hex("#E5352B"); Gray = Hex("#8E8E93");
                ControlBg = Hex("#FFFFFF"); ControlBorder = Hex("#D1D1D6"); ControlHover = Hex("#F2F2F4"); Hover = Color.FromArgb(0x0F, 0, 0, 0);
            }
            var res = Application.Current.Resources;
            res["WindowBg"] = B(WindowBg); res["CardBg"] = B(CardBg); res["InsetBg"] = B(InsetBg);
            res["TextBrush"] = B(Text); res["SecondaryBrush"] = B(Secondary); res["TertiaryBrush"] = B(Tertiary);
            res["SeparatorBrush"] = B(Separator); res["AccentBrush"] = B(Accent); res["AccentHover"] = B(Shade(Accent, dark ? 1.12 : 0.9));
            res["AccentPressed"] = B(Shade(Accent, dark ? 0.9 : 0.8)); res["ControlBg"] = B(ControlBg); res["ControlBorder"] = B(ControlBorder);
            res["ControlHover"] = B(ControlHover); res["ControlPressed"] = B(Shade(ControlHover, dark ? 1.15 : 0.94)); res["HoverBrush"] = B(Hover);
            res["MenuBg"] = B(dark ? Hex("#2C2C2E") : Hex("#FFFFFF")); res["ThumbBrush"] = B(dark ? Color.FromArgb(0x70, 255, 255, 255) : Color.FromArgb(0x60, 0, 0, 0));
            res["RedBrush"] = B(Red);
        }

        public static Color Hex(string s) => (Color)ColorConverter.ConvertFromString(s);
        public static SolidColorBrush B(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
        public static SolidColorBrush B(Color c, double opacity) => B(Color.FromArgb((byte)(c.A * opacity), c.R, c.G, c.B));

        static Color Shade(Color c, double f) => Color.FromRgb(
            (byte)Math.Min(255, c.R * f), (byte)Math.Min(255, c.G * f), (byte)Math.Min(255, c.B * f));

        public static Color HealthColor(Health h) => h switch
        {
            Health.Good => Green,
            Health.Degraded => Orange,
            Health.Down => Red,
            _ => Gray,
        };

        public static Color? OpticsTint(OpticalStatus s) => s switch
        {
            OpticalStatus.Ok => (Color?)null,
            OpticalStatus.Warning => Orange,
            _ => Red,
        };

        public static Color? PingTint(PingResult p) => p == null || p.Health == Health.Good ? (Color?)null : HealthColor(p.Health);

        /// Dark title bars on Windows 10 20H1+ / 11.
        public static void ApplyTitleBar(Window w)
        {
            try
            {
                var hwnd = new WindowInteropHelper(w).Handle;
                if (hwnd == IntPtr.Zero) return;
                int on = Dark ? 1 : 0;
                if (DwmSetWindowAttribute(hwnd, 20, ref on, 4) != 0) DwmSetWindowAttribute(hwnd, 19, ref on, 4);
                // Rounded corners on Windows 11 (no-op elsewhere).
                int round = 2;
                DwmSetWindowAttribute(hwnd, 33, ref round, 4);
            }
            catch { }
        }

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        /// Control templates (buttons, text boxes, scroll bars, menus, tooltips…), parsed at runtime.
        public static ResourceDictionary Styles() => (ResourceDictionary)XamlReader.Parse(StylesXaml);

        const string StylesXaml = @"
<ResourceDictionary xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
                    xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>

  <Style x:Key='FocusVisual'>
    <Setter Property='Control.Template'>
      <Setter.Value>
        <ControlTemplate>
          <Border CornerRadius='7' BorderThickness='2' BorderBrush='{DynamicResource AccentBrush}' Margin='-3'/>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style x:Key='Bordered' TargetType='Button'>
    <Setter Property='Foreground' Value='{DynamicResource TextBrush}'/>
    <Setter Property='Background' Value='{DynamicResource ControlBg}'/>
    <Setter Property='BorderBrush' Value='{DynamicResource ControlBorder}'/>
    <Setter Property='Padding' Value='10,4'/>
    <Setter Property='FontSize' Value='12.5'/>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='FocusVisualStyle' Value='{StaticResource FocusVisual}'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='Button'>
          <Border x:Name='bd' CornerRadius='6' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}'
                  BorderThickness='1' Padding='{TemplateBinding Padding}' SnapsToDevicePixels='True'>
            <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center' RecognizesAccessKey='False'/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='bd' Property='Background' Value='{DynamicResource ControlHover}'/></Trigger>
            <Trigger Property='IsPressed' Value='True'><Setter TargetName='bd' Property='Background' Value='{DynamicResource ControlPressed}'/></Trigger>
            <Trigger Property='IsEnabled' Value='False'><Setter TargetName='bd' Property='Opacity' Value='0.45'/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style x:Key='Prominent' TargetType='Button' BasedOn='{StaticResource Bordered}'>
    <Setter Property='Foreground' Value='White'/>
    <Setter Property='Background' Value='{DynamicResource AccentBrush}'/>
    <Setter Property='BorderBrush' Value='Transparent'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='Button'>
          <Border x:Name='bd' CornerRadius='6' Background='{TemplateBinding Background}' Padding='{TemplateBinding Padding}' SnapsToDevicePixels='True'>
            <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center' RecognizesAccessKey='False'/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='bd' Property='Opacity' Value='0.88'/></Trigger>
            <Trigger Property='IsPressed' Value='True'><Setter TargetName='bd' Property='Opacity' Value='0.75'/></Trigger>
            <Trigger Property='IsEnabled' Value='False'><Setter TargetName='bd' Property='Opacity' Value='0.4'/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style x:Key='Plain' TargetType='Button'>
    <Setter Property='Foreground' Value='{DynamicResource TextBrush}'/>
    <Setter Property='Background' Value='Transparent'/>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='FocusVisualStyle' Value='{StaticResource FocusVisual}'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='Button'>
          <Border x:Name='bd' Background='{TemplateBinding Background}' CornerRadius='6' Padding='{TemplateBinding Padding}'>
            <ContentPresenter HorizontalAlignment='{TemplateBinding HorizontalContentAlignment}' VerticalAlignment='Center' RecognizesAccessKey='False'/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='bd' Property='Background' Value='{DynamicResource HoverBrush}'/></Trigger>
            <Trigger Property='IsEnabled' Value='False'><Setter TargetName='bd' Property='Opacity' Value='0.45'/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style x:Key='Segment' TargetType='RadioButton'>
    <Setter Property='Foreground' Value='{DynamicResource TextBrush}'/>
    <Setter Property='FontSize' Value='12.5'/>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='RadioButton'>
          <Border x:Name='bd' CornerRadius='5' Background='Transparent' Padding='10,3' Margin='1'>
            <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center' RecognizesAccessKey='False'/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='bd' Property='Background' Value='{DynamicResource HoverBrush}'/></Trigger>
            <Trigger Property='IsChecked' Value='True'>
              <Setter TargetName='bd' Property='Background' Value='{DynamicResource ControlBg}'/>
              <Setter TargetName='bd' Property='Effect'><Setter.Value><DropShadowEffect BlurRadius='3' ShadowDepth='0.5' Opacity='0.18'/></Setter.Value></Setter>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style x:Key='Switch' TargetType='CheckBox'>
    <Setter Property='Foreground' Value='{DynamicResource TextBrush}'/>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='FocusVisualStyle' Value='{StaticResource FocusVisual}'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='CheckBox'>
          <Grid Background='Transparent'>
            <Grid.ColumnDefinitions><ColumnDefinition Width='*'/><ColumnDefinition Width='Auto'/></Grid.ColumnDefinitions>
            <ContentPresenter VerticalAlignment='Center' Margin='0,0,12,0' RecognizesAccessKey='False'/>
            <Border x:Name='track' Grid.Column='1' Width='40' Height='20' CornerRadius='10' BorderThickness='1'
                    BorderBrush='{DynamicResource SecondaryBrush}' Background='Transparent' VerticalAlignment='Center'>
              <Ellipse x:Name='knob' Width='12' Height='12' Fill='{DynamicResource SecondaryBrush}' HorizontalAlignment='Left' Margin='4,0,0,0'/>
            </Border>
          </Grid>
          <ControlTemplate.Triggers>
            <Trigger Property='IsChecked' Value='True'>
              <Setter TargetName='track' Property='Background' Value='{DynamicResource AccentBrush}'/>
              <Setter TargetName='track' Property='BorderBrush' Value='{DynamicResource AccentBrush}'/>
              <Setter TargetName='knob' Property='Fill' Value='White'/>
              <Setter TargetName='knob' Property='HorizontalAlignment' Value='Right'/>
              <Setter TargetName='knob' Property='Margin' Value='0,0,4,0'/>
            </Trigger>
            <Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='0.45'/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style TargetType='TextBox'>
    <Setter Property='Foreground' Value='{DynamicResource TextBrush}'/>
    <Setter Property='Background' Value='{DynamicResource InsetBg}'/>
    <Setter Property='BorderBrush' Value='{DynamicResource ControlBorder}'/>
    <Setter Property='CaretBrush' Value='{DynamicResource TextBrush}'/>
    <Setter Property='SelectionBrush' Value='{DynamicResource AccentBrush}'/>
    <Setter Property='Padding' Value='6,4'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='TextBox'>
          <Border x:Name='bd' CornerRadius='6' BorderThickness='1' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}'>
            <ScrollViewer x:Name='PART_ContentHost' Margin='{TemplateBinding Padding}' VerticalAlignment='Center'/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='bd' Property='BorderBrush' Value='{DynamicResource AccentBrush}'/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style TargetType='PasswordBox'>
    <Setter Property='Foreground' Value='{DynamicResource TextBrush}'/>
    <Setter Property='Background' Value='{DynamicResource InsetBg}'/>
    <Setter Property='BorderBrush' Value='{DynamicResource ControlBorder}'/>
    <Setter Property='CaretBrush' Value='{DynamicResource TextBrush}'/>
    <Setter Property='SelectionBrush' Value='{DynamicResource AccentBrush}'/>
    <Setter Property='Padding' Value='6,4'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='PasswordBox'>
          <Border x:Name='bd' CornerRadius='6' BorderThickness='1' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}'>
            <ScrollViewer x:Name='PART_ContentHost' Margin='{TemplateBinding Padding}' VerticalAlignment='Center'/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='bd' Property='BorderBrush' Value='{DynamicResource AccentBrush}'/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style TargetType='ScrollBar'>
    <Setter Property='Width' Value='10'/>
    <Setter Property='MinWidth' Value='10'/>
    <Setter Property='Background' Value='Transparent'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='ScrollBar'>
          <Grid Background='Transparent'>
            <Track x:Name='PART_Track' IsDirectionReversed='True'>
              <Track.Thumb>
                <Thumb>
                  <Thumb.Template>
                    <ControlTemplate TargetType='Thumb'>
                      <Border x:Name='t' CornerRadius='3' Width='6' Margin='0,2' Background='{DynamicResource ThumbBrush}'/>
                      <ControlTemplate.Triggers>
                        <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='t' Property='Width' Value='8'/></Trigger>
                      </ControlTemplate.Triggers>
                    </ControlTemplate>
                  </Thumb.Template>
                </Thumb>
              </Track.Thumb>
            </Track>
          </Grid>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
    <Style.Triggers>
      <Trigger Property='Orientation' Value='Horizontal'>
        <Setter Property='Width' Value='Auto'/><Setter Property='MinWidth' Value='0'/><Setter Property='Height' Value='0'/><Setter Property='Visibility' Value='Collapsed'/>
      </Trigger>
    </Style.Triggers>
  </Style>

  <Style TargetType='ContextMenu'>
    <Setter Property='Foreground' Value='{DynamicResource TextBrush}'/>
    <Setter Property='SnapsToDevicePixels' Value='True'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='ContextMenu'>
          <Border Background='{DynamicResource MenuBg}' BorderBrush='{DynamicResource ControlBorder}' BorderThickness='1' CornerRadius='8' Padding='4' Margin='0,0,8,8'>
            <Border.Effect><DropShadowEffect BlurRadius='12' ShadowDepth='3' Opacity='0.22'/></Border.Effect>
            <StackPanel IsItemsHost='True' KeyboardNavigation.DirectionalNavigation='Cycle'/>
          </Border>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style TargetType='MenuItem'>
    <Setter Property='Foreground' Value='{DynamicResource TextBrush}'/>
    <Setter Property='FontSize' Value='13'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='MenuItem'>
          <Border x:Name='bd' CornerRadius='5' Padding='10,5,24,5' Background='Transparent' MinWidth='170'>
            <Grid>
              <Grid.ColumnDefinitions><ColumnDefinition Width='24'/><ColumnDefinition Width='*'/></Grid.ColumnDefinitions>
              <ContentPresenter ContentSource='Icon' VerticalAlignment='Center'/>
              <ContentPresenter Grid.Column='1' ContentSource='Header' VerticalAlignment='Center' RecognizesAccessKey='False'/>
            </Grid>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsHighlighted' Value='True'>
              <Setter TargetName='bd' Property='Background' Value='{DynamicResource AccentBrush}'/>
              <Setter Property='Foreground' Value='White'/>
            </Trigger>
            <Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='0.45'/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style TargetType='Separator'>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='Separator'>
          <Border Height='1' Margin='8,4' Background='{DynamicResource SeparatorBrush}'/>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style TargetType='ToolTip'>
    <Setter Property='Foreground' Value='{DynamicResource TextBrush}'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='ToolTip'>
          <Border Background='{DynamicResource MenuBg}' BorderBrush='{DynamicResource ControlBorder}' BorderThickness='1' CornerRadius='6' Padding='8,5' MaxWidth='360'>
            <ContentPresenter>
              <ContentPresenter.Resources>
                <Style TargetType='TextBlock'><Setter Property='TextWrapping' Value='Wrap'/></Style>
              </ContentPresenter.Resources>
            </ContentPresenter>
          </Border>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style TargetType='ProgressBar'>
    <Setter Property='Height' Value='5'/>
    <Setter Property='Foreground' Value='{DynamicResource AccentBrush}'/>
    <Setter Property='Background' Value='{DynamicResource SeparatorBrush}'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='ProgressBar'>
          <Grid>
            <Border x:Name='PART_Track' CornerRadius='2.5' Background='{TemplateBinding Background}'/>
            <Border x:Name='PART_Indicator' CornerRadius='2.5' Background='{TemplateBinding Foreground}' HorizontalAlignment='Left'/>
          </Grid>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
</ResourceDictionary>";
    }
}
