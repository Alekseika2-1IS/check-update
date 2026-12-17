using System;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace UpdateHub
{
    public partial class MainWindow
    {
        [DataContract]
        private sealed class UpdateGuideContent
        {
            [DataMember(Name = "offsets")] public double[][] Offsets { get; set; }
            [DataMember(Name = "scenarios")] public GuideScenario[] Scenarios { get; set; }
        }

        [DataContract]
        private sealed class GuideScenario
        {
            [DataMember(Name = "name")] public string Name { get; set; }
            [DataMember(Name = "steps")] public GuideStep[] Steps { get; set; }
        }

        [DataContract]
        private sealed class GuideStep
        {
            [DataMember(Name = "label")] public string Label { get; set; }
            [DataMember(Name = "title")] public string Title { get; set; }
            [DataMember(Name = "text")] public string Text { get; set; }
            [DataMember(Name = "hint")] public string Hint { get; set; }
            [DataMember(Name = "station")] public int Station { get; set; }
            [DataMember(Name = "backup")] public bool Backup { get; set; }
            [DataMember(Name = "warning")] public bool Warning { get; set; }
        }

        private Window BuildUpdateGuide(Window owner)
        {
            UpdateGuideContent content;
            ResourceDictionary art;
            var assembly = typeof(MainWindow).Assembly;
            using (var stream = assembly.GetManifestResourceStream("CheckUpdate.UpdateGuide.json"))
                content = (UpdateGuideContent)new DataContractJsonSerializer(typeof(UpdateGuideContent)).ReadObject(stream);
            using (var stream = assembly.GetManifestResourceStream("CheckUpdate.UpdateGuide.xaml"))
                art = (ResourceDictionary)XamlReader.Load(stream);

            var scene = new UpdateGuideScene(art, content.Offsets);
            var image = new Image { Source = scene.Image, Stretch = Stretch.Uniform, Margin = new Thickness(-4, 6, -4, 5) };
            AutomationProperties.SetName(image, "Картридж на станциях проверки обновлений");

            var accent = Paint("#AAF1DC");
            var inactiveText = Paint("#EDF4FC");
            var inactiveFace = Paint("#172530");
            var inactiveBorder = Paint("#344956");
            var activeText = Paint("#102C27");

            var readout = Label("", 12, "#C2D4DE");
            readout.Margin = new Thickness(0, 4, 0, 0);
            var bench = new StackPanel();
            bench.Children.Add(Label("Стенд обновлений", 12, "#AFC6D1"));
            bench.Children.Add(image);
            bench.Children.Add(readout);

            var progress = Label("", 12, "#AAF1DC");
            var title = Label("", 20, "#EDF4FC");
            title.Name = "GuideStageTitle";
            title.FontWeight = FontWeights.SemiBold;
            title.Margin = new Thickness(0, 8, 0, 8);
            var explanation = Label("", 13, "#C1D0DB");
            var details = new StackPanel();
            details.Children.Add(progress);
            details.Children.Add(title);
            details.Children.Add(explanation);

            var illustration = new Grid { Margin = new Thickness(0, 6, 0, 10) };
            illustration.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(5, GridUnitType.Star) });
            illustration.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(4, GridUnitType.Star) });
            var benchCard = Card(bench, "#121E32", new Thickness(12));
            illustration.Children.Add(benchCard);
            var detailCard = Card(details, "#18223A", new Thickness(15));
            detailCard.Margin = new Thickness(10, 0, 0, 0);
            Grid.SetColumn(detailCard, 1);
            illustration.Children.Add(detailCard);

            var scenarioButtons = new WrapPanel { Name = "GuideScenarios" };
            var stepButtons = new WrapPanel { Name = "GuideSteps" };
            var transport = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
            var previous = GuideButton("←");
            AutomationProperties.SetName(previous, "Предыдущий этап");
            var playback = GuideButton("Проиграть");
            playback.MinWidth = 100;
            var next = GuideButton("→");
            AutomationProperties.SetName(next, "Следующий этап");
            transport.Children.Add(previous);
            transport.Children.Add(playback);
            transport.Children.Add(next);

            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
            Action stop = () => { timer.Stop(); playback.Content = "Проиграть"; };
            int scenarioIndex = 0;
            int stepIndex = 0;

            Action<WrapPanel, int> highlight = (buttons, index) =>
            {
                for (int i = 0; i < buttons.Children.Count; i++)
                {
                    var button = (Button)buttons.Children[i];
                    bool selected = i == index;
                    button.Background = selected ? accent : inactiveFace;
                    button.BorderBrush = selected ? accent : inactiveBorder;
                    button.Foreground = selected ? activeText : inactiveText;
                    AutomationProperties.SetItemStatus(button, selected ? "Выбрано" : "");
                }
            };
            Action<int> showStep = index =>
            {
                var steps = content.Scenarios[scenarioIndex].Steps;
                stepIndex = Math.Max(0, Math.Min(index, steps.Length - 1));
                var step = steps[stepIndex];
                highlight(stepButtons, stepIndex);
                title.Text = step.Title;
                explanation.Text = step.Text;
                progress.Text = "Этап " + (stepIndex + 1) + " из " + steps.Length;
                readout.Text = step.Hint;
                var stageColor = scene.Show(step);
                progress.Foreground = readout.Foreground = stageColor;
                benchCard.BorderBrush = detailCard.BorderBrush = scene.FrameAccent;
                var selectedStep = (Button)stepButtons.Children[stepIndex];
                selectedStep.Background = selectedStep.BorderBrush = stageColor;
                previous.IsEnabled = stepIndex > 0;
                next.IsEnabled = stepIndex < steps.Length - 1;
            };
            Action<int> showScenario = index =>
            {
                stop();
                scenarioIndex = index;
                highlight(scenarioButtons, index);
                stepButtons.Children.Clear();
                var steps = content.Scenarios[index].Steps;
                for (int i = 0; i < steps.Length; i++)
                {
                    int target = i;
                    var button = GuideButton(steps[i].Label);
                    button.Click += (s, e) => { stop(); showStep(target); };
                    stepButtons.Children.Add(button);
                }
                showStep(0);
            };

            for (int i = 0; i < content.Scenarios.Length; i++)
            {
                int target = i;
                var button = GuideButton(content.Scenarios[i].Name);
                button.Click += (s, e) => showScenario(target);
                scenarioButtons.Children.Add(button);
            }
            previous.Click += (s, e) => { stop(); showStep(stepIndex - 1); };
            next.Click += (s, e) => { stop(); showStep(stepIndex + 1); };
            timer.Tick += (s, e) =>
            {
                showStep(stepIndex + 1);
                if (!next.IsEnabled) stop();
            };
            playback.Click += (s, e) =>
            {
                if (timer.IsEnabled) { stop(); return; }
                if (!next.IsEnabled) showStep(0);
                playback.Content = "Пауза";
                timer.Start();
            };

            var panel = new StackPanel { Margin = new Thickness(0, 0, 5, 0) };
            panel.Children.Add(scenarioButtons);
            panel.Children.Add(illustration);
            panel.Children.Add(stepButtons);
            panel.Children.Add(transport);
            var viewer = new ScrollViewer
            {
                Content = panel,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                MaxHeight = Math.Max(120, SystemParameters.WorkArea.Height - 235)
            };
            var dialog = BuildConfirmation("Как работают обновления", "Как работают обновления",
                "Выбери сценарий и пройди его по шагам.", viewer, null, null, "Закрыть", 900);
            dialog.Owner = owner;
            dialog.PreviewKeyDown += (s, e) =>
            {
                if (e.Key != Key.Left && e.Key != Key.Right) return;
                stop();
                showStep(stepIndex + (e.Key == Key.Left ? -1 : 1));
                e.Handled = true;
            };
            dialog.Closed += (s, e) => stop();
            showScenario(0);
            return dialog;
        }

        private static Button GuideButton(string text)
        {
            return new Button { Content = text, Margin = new Thickness(0, 0, 6, 6),
                Padding = new Thickness(9, 4, 9, 4), MinHeight = 32, FontSize = 12 };
        }

        private sealed class UpdateGuideScene
        {
            private static readonly string[] StationColors = { "#57D9FF", "#BFA6FF", "#FFD088", "#57E8D0", "#99F0A8" };
            private static readonly Rect Viewport = new Rect(61, 43, 658, 298);
            private readonly ResourceDictionary art;
            private readonly double[][] stops;
            private readonly Point cartridgeCenter;
            private readonly DrawingGroup reserve = new DrawingGroup();
            private readonly DrawingGroup wake = new DrawingGroup();
            private readonly DrawingGroup pulse = new DrawingGroup();
            private readonly ScaleTransform pulseScale = new ScaleTransform();
            private readonly GeometryDrawing stationLamp = new GeometryDrawing();
            private readonly GeometryDrawing stationLight = new GeometryDrawing();
            private readonly GeometryDrawing cartridgeLamp;
            private readonly TranslateTransform carriageOffset = new TranslateTransform();
            private bool initialized;

            public DrawingImage Image { get; private set; }
            public Brush FrameAccent { get; private set; }

            public UpdateGuideScene(ResourceDictionary art, double[][] stops)
            {
                this.art = art;
                this.stops = stops;
                var clip = new RectangleGeometry(Viewport, 10, 10);
                var drawing = new DrawingGroup { ClipGeometry = clip };
                AddBackdrop(drawing, clip);
                drawing.Children.Add((DrawingGroup)art["Bench"]);
                reserve.Children.Add((DrawingGroup)art["Reserve"]);
                drawing.Children.Add(reserve);
                drawing.Children.Add(stationLight);
                drawing.Children.Add(wake);
                pulse.Transform = pulseScale;
                drawing.Children.Add(pulse);
                drawing.Children.Add(stationLamp);
                var carriage = new DrawingGroup { Transform = carriageOffset };
                carriage.Children.Add((DrawingGroup)art["Cartridge"]);
                cartridgeLamp = ((GeometryDrawing)((DrawingGroup)art["CartridgeLamp"]).Children[0]).Clone();
                carriage.Children.Add(cartridgeLamp);
                var lamp = cartridgeLamp.Geometry.Bounds;
                cartridgeCenter = new Point(lamp.X + lamp.Width / 2, lamp.Y + lamp.Height / 2 + 5);
                drawing.Children.Add(carriage);
                Image = new DrawingImage(drawing);
            }

            public Brush Show(GuideStep step)
            {
                var hue = (Color)ColorConverter.ConvertFromString(step.Warning ? "#FFA98E" : StationColors[step.Station]);
                var tint = new SolidColorBrush(hue);
                FrameAccent = new SolidColorBrush(Alpha(hue, 90));
                var from = new Vector(carriageOffset.X, carriageOffset.Y);
                var stop = stops[step.Station];
                var target = new Vector(stop[0], stop[1]);
                bool animate = initialized && SystemParameters.ClientAreaAnimation;
                var travel = TimeSpan.FromMilliseconds(!animate || (target - from).Length < 1 ? 0 :
                    Math.Min(760, 420 + (target - from).Length * 0.72));
                var signal = (GeometryDrawing)((DrawingGroup)art["Signal" + step.Station]).Children[0];
                var bounds = signal.Geometry.Bounds;
                var center = new Point(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
                stationLamp.Geometry = signal.Geometry;
                stationLamp.Brush = cartridgeLamp.Brush = tint;
                stationLight.Geometry = new EllipseGeometry(center, 53, 38);
                var halo = new RadialGradientBrush();
                halo.GradientStops.Add(new GradientStop(Alpha(hue, 85), 0));
                halo.GradientStops.Add(new GradientStop(Alpha(hue, 32), 0.45));
                halo.GradientStops.Add(new GradientStop(Alpha(hue, 0), 1));
                stationLight.Brush = halo;
                reserve.Opacity = step.Backup ? 1 : 0.25;
                MoveAxis(TranslateTransform.XProperty, from.X, target.X, travel);
                MoveAxis(TranslateTransform.YProperty, from.Y, target.Y, travel);
                ShowMotion(from, target, center, hue, travel, animate);
                initialized = true;
                return tint;
            }

            private static void AddBackdrop(DrawingGroup drawing, Geometry clip)
            {
                var backdrop = new LinearGradientBrush((Color)ColorConverter.ConvertFromString("#182C49"),
                    (Color)ColorConverter.ConvertFromString("#100F26"), 25);
                drawing.Children.Add(new GeometryDrawing(backdrop, null, clip));
                var grid = new StreamGeometry();
                using (var context = grid.Open())
                {
                    for (int x = 68; x < Viewport.Right; x += 22)
                    {
                        context.BeginFigure(new Point(x, Viewport.Top), false, false);
                        context.LineTo(new Point(x, Viewport.Bottom), true, false);
                    }
                    for (int y = 52; y < Viewport.Bottom; y += 22)
                    {
                        context.BeginFigure(new Point(Viewport.Left, y), false, false);
                        context.LineTo(new Point(Viewport.Right, y), true, false);
                    }
                }
                drawing.Children.Add(new GeometryDrawing(null, new Pen(Paint("#204B6594"), 1), grid));
            }

            private void MoveAxis(DependencyProperty axis, double from, double target, TimeSpan travel)
            {
                carriageOffset.BeginAnimation(axis, null);
                carriageOffset.SetValue(axis, target);
                if (travel > TimeSpan.Zero)
                    carriageOffset.BeginAnimation(axis, new DoubleAnimation(from, target, travel)
                    {
                        EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut },
                        FillBehavior = FillBehavior.Stop
                    });
            }

            private void ShowMotion(Vector from, Vector target, Point center, Color hue, TimeSpan travel, bool animate)
            {
                wake.BeginAnimation(DrawingGroup.OpacityProperty, null);
                pulse.BeginAnimation(DrawingGroup.OpacityProperty, null);
                pulseScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                pulseScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                wake.Children.Clear();
                pulse.Children.Clear();
                wake.Opacity = pulse.Opacity = 0;
                if (!animate) return;

                if (travel > TimeSpan.Zero)
                {
                    var rail = new LineGeometry(cartridgeCenter + from, cartridgeCenter + target);
                    var gradient = new LinearGradientBrush(Alpha(hue, 0), Alpha(hue, 132), rail.StartPoint, rail.EndPoint)
                    { MappingMode = BrushMappingMode.Absolute };
                    wake.Children.Add(new GeometryDrawing(null, new Pen(new SolidColorBrush(Alpha(hue, 46)), 12), rail));
                    wake.Children.Add(new GeometryDrawing(null, new Pen(gradient, 3) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, rail));
                    wake.BeginAnimation(DrawingGroup.OpacityProperty, new DoubleAnimation(0.9, 0, travel + TimeSpan.FromMilliseconds(420))
                    { FillBehavior = FillBehavior.Stop });
                }

                pulseScale.CenterX = center.X;
                pulseScale.CenterY = center.Y;
                pulse.Children.Add(new GeometryDrawing(null, new Pen(new SolidColorBrush(hue), 1.4),
                    new EllipseGeometry(center, 20, 10)));
                var duration = TimeSpan.FromMilliseconds(620);
                pulse.BeginAnimation(DrawingGroup.OpacityProperty, new DoubleAnimation(0.9, 0, duration)
                { BeginTime = travel, FillBehavior = FillBehavior.Stop });
                var ring = new DoubleAnimation(0.8, 2.45, duration) { BeginTime = travel, FillBehavior = FillBehavior.Stop };
                pulseScale.BeginAnimation(ScaleTransform.ScaleXProperty, ring);
                pulseScale.BeginAnimation(ScaleTransform.ScaleYProperty, ring);
            }

            private static Color Alpha(Color color, byte alpha) { return Color.FromArgb(alpha, color.R, color.G, color.B); }
        }
    }
}
