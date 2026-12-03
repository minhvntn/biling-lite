using System.Collections.Specialized;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;

namespace Server.Admin.App;

public partial class MainWindow : Window
{
    private const double FloorMapGridSnap = 20.0;
    private const double FloorMapCardWidth = 136.0;
    private const double FloorMapCardHeight = 96.0;

    private bool _floorMapInitialized;
    private FloorMapLayoutConfig _floorMapLayout = new();
    private readonly Dictionary<string, Border> _floorMapMachineCards = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Border> _floorMapZoneBorders = new(StringComparer.OrdinalIgnoreCase);

    // Drag state
    private UIElement? _floorMapDraggingElement;
    private string? _floorMapDraggingPcId;
    private FloorMapZoneConfig? _floorMapDraggingZone;
    private bool _floorMapResizingZone;
    private Point _floorMapDragStartCanvasPoint;
    private double _floorMapDragOrigLeft;
    private double _floorMapDragOrigTop;
    private double _floorMapDragOrigWidth;
    private double _floorMapDragOrigHeight;
    private bool _floorMapDidMoveDuringDrag;

    private static string FloorMapLayoutFilePath =>
        System.IO.Path.Combine(AppContext.BaseDirectory, "floor-map-layout.json");

    private sealed class FloorMapLayoutConfig
    {
        public List<FloorMapZoneConfig> Zones { get; set; } = new();
        public Dictionary<string, FloorMapPosition> Machines { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private sealed class FloorMapZoneConfig
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Name { get; set; } = "Khu vực";
        public string ColorKey { get; set; } = "blue";
        public double X { get; set; } = 20;
        public double Y { get; set; } = 20;
        public double Width { get; set; } = 480;
        public double Height { get; set; } = 320;
    }

    private sealed class FloorMapPosition
    {
        public double X { get; set; }
        public double Y { get; set; }
    }

    private bool IsFloorMapEditMode => FloorMapEditModeCheckBox?.IsChecked == true;

    private void EnsureFloorMapInitializedAndSync()
    {
        if (!_floorMapInitialized)
        {
            _floorMapInitialized = true;
            LoadFloorMapLayout();
            _machineRows.CollectionChanged += FloorMapMachineRows_CollectionChanged;
            RenderFloorMapZones();
        }

        SyncFloorMapMachineCards();
    }

    private void FloorMapMachineRows_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_machineViewMode == "FloorMap")
        {
            SyncFloorMapMachineCards();
        }
    }

    private void LoadFloorMapLayout()
    {
        try
        {
            if (File.Exists(FloorMapLayoutFilePath))
            {
                var json = File.ReadAllText(FloorMapLayoutFilePath);
                var loaded = JsonSerializer.Deserialize<FloorMapLayoutConfig>(json, new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true
                });
                if (loaded is not null)
                {
                    _floorMapLayout = loaded;
                    _floorMapLayout.Zones ??= new List<FloorMapZoneConfig>();
                    _floorMapLayout.Machines = new Dictionary<string, FloorMapPosition>(
                        loaded.Machines ?? new Dictionary<string, FloorMapPosition>(),
                        StringComparer.OrdinalIgnoreCase);
                    return;
                }
            }
        }
        catch
        {
            // Fall back to default layout
        }

        _floorMapLayout = new FloorMapLayoutConfig
        {
            Zones = new List<FloorMapZoneConfig>
            {
                new() { Id = "zone-standard", Name = "Khu Thường", ColorKey = "blue", X = 20, Y = 20, Width = 500, Height = 300 },
                new() { Id = "zone-vip", Name = "Khu VIP", ColorKey = "amber", X = 540, Y = 20, Width = 500, Height = 300 },
                new() { Id = "zone-couple", Name = "Khu Couple", ColorKey = "pink", X = 20, Y = 340, Width = 500, Height = 260 },
                new() { Id = "zone-arena", Name = "Khu Thi đấu", ColorKey = "purple", X = 540, Y = 340, Width = 500, Height = 260 },
            },
            Machines = new Dictionary<string, FloorMapPosition>(StringComparer.OrdinalIgnoreCase)
        };
    }

    private void SaveFloorMapLayout()
    {
        try
        {
            var json = JsonSerializer.Serialize(_floorMapLayout, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(FloorMapLayoutFilePath, json);
        }
        catch
        {
            // Ignore write errors
        }
    }

    private static (string Bg, string Border, string HeaderBg, string HeaderFg) GetZonePalette(string colorKey)
    {
        return (colorKey ?? "blue").ToLowerInvariant() switch
        {
            "amber" => ("#99FFFBEB", "#FCD34D", "#FEF3C7", "#92400E"),
            "pink" => ("#99FDF2F8", "#F9A8D4", "#FCE7F3", "#9D174D"),
            "purple" => ("#99F5F3FF", "#C4B5FD", "#EDE9FE", "#5B21B6"),
            "emerald" => ("#99ECFDF5", "#6EE7B7", "#D1FAE5", "#065F46"),
            _ => ("#99EFF6FF", "#93C5FD", "#DBEAFE", "#1E40AF"),
        };
    }

    private static Brush BrushFromHex(string hex) =>
        (Brush)new BrushConverter().ConvertFromString(hex)!;

    private void RenderFloorMapZones()
    {
        if (FloorMapCanvas is null) return;

        foreach (var border in _floorMapZoneBorders.Values)
        {
            FloorMapCanvas.Children.Remove(border);
        }
        _floorMapZoneBorders.Clear();

        foreach (var zone in _floorMapLayout.Zones)
        {
            var zoneBorder = CreateZoneElement(zone);
            _floorMapZoneBorders[zone.Id] = zoneBorder;
            Canvas.SetLeft(zoneBorder, zone.X);
            Canvas.SetTop(zoneBorder, zone.Y);
            Panel.SetZIndex(zoneBorder, 1);
            FloorMapCanvas.Children.Add(zoneBorder);
        }
    }

    private Border CreateZoneElement(FloorMapZoneConfig zone)
    {
        var (bg, borderHex, headerBg, headerFg) = GetZonePalette(zone.ColorKey);

        var root = new Border
        {
            Width = Math.Max(180, zone.Width),
            Height = Math.Max(140, zone.Height),
            Background = BrushFromHex(bg),
            BorderBrush = BrushFromHex(borderHex),
            BorderThickness = new Thickness(1.5),
            CornerRadius = new CornerRadius(14),
            Tag = zone,
        };

        var grid = new Grid();

        // Top-left Zone Header Pill
        var headerPill = new Border
        {
            Background = BrushFromHex(headerBg),
            BorderBrush = BrushFromHex(borderHex),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 4, 10, 4),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(10, 10, 0, 0),
            Cursor = IsFloorMapEditMode ? Cursors.SizeAll : Cursors.Arrow,
        };

        var titleText = new TextBlock
        {
            Text = zone.Name,
            FontSize = 12,
            FontWeight = FontWeights.Bold,
            Foreground = BrushFromHex(headerFg),
            VerticalAlignment = VerticalAlignment.Center
        };
        headerPill.Child = titleText;

        // Zone Context Menu (Rename / Color / Delete)
        var zoneMenu = new ContextMenu();
        var renameItem = new MenuItem { Header = "Đổi tên khu vực..." };
        renameItem.Click += (_, _) => RenameFloorMapZone(zone);
        var deleteItem = new MenuItem { Header = "Xóa khu vực này", Foreground = BrushFromHex("#DC2626") };
        deleteItem.Click += (_, _) => DeleteFloorMapZone(zone);

        var colorMenu = new MenuItem { Header = "Đổi màu khu vực" };
        foreach (var (key, label) in new[] { ("blue", "Xanh dương (Thường)"), ("amber", "Vàng cam (VIP)"), ("pink", "Hồng (Couple)"), ("purple", "Tím (Thi đấu)"), ("emerald", "Xanh lá") })
        {
            var cItem = new MenuItem { Header = label };
            var capturedKey = key;
            cItem.Click += (_, _) =>
            {
                zone.ColorKey = capturedKey;
                SaveFloorMapLayout();
                RenderFloorMapZones();
            };
            colorMenu.Items.Add(cItem);
        }

        zoneMenu.Items.Add(renameItem);
        zoneMenu.Items.Add(colorMenu);
        zoneMenu.Items.Add(new Separator());
        zoneMenu.Items.Add(deleteItem);
        headerPill.ContextMenu = zoneMenu;

        headerPill.MouseLeftButtonDown += (s, e) =>
        {
            if (!IsFloorMapEditMode) return;
            _floorMapDraggingElement = root;
            _floorMapDraggingZone = zone;
            _floorMapDraggingPcId = null;
            _floorMapResizingZone = false;
            _floorMapDidMoveDuringDrag = false;
            _floorMapDragStartCanvasPoint = e.GetPosition(FloorMapCanvas);
            _floorMapDragOrigLeft = Canvas.GetLeft(root);
            _floorMapDragOrigTop = Canvas.GetTop(root);
            headerPill.CaptureMouse();
            e.Handled = true;
        };

        headerPill.MouseMove += (s, e) =>
        {
            if (_floorMapDraggingElement != root || _floorMapDraggingZone != zone || _floorMapResizingZone) return;
            var pos = e.GetPosition(FloorMapCanvas);
            var dx = pos.X - _floorMapDragStartCanvasPoint.X;
            var dy = pos.Y - _floorMapDragStartCanvasPoint.Y;
            if (Math.Abs(dx) > 2 || Math.Abs(dy) > 2) _floorMapDidMoveDuringDrag = true;

            var newLeft = SnapToGrid(Math.Max(0, Math.Min(FloorMapCanvas.Width - root.Width, _floorMapDragOrigLeft + dx)));
            var newTop = SnapToGrid(Math.Max(0, Math.Min(FloorMapCanvas.Height - root.Height, _floorMapDragOrigTop + dy)));
            Canvas.SetLeft(root, newLeft);
            Canvas.SetTop(root, newTop);
            zone.X = newLeft;
            zone.Y = newTop;
        };

        headerPill.MouseLeftButtonUp += (s, e) =>
        {
            if (_floorMapDraggingElement != root || _floorMapDraggingZone != zone) return;
            headerPill.ReleaseMouseCapture();
            _floorMapDraggingElement = null;
            _floorMapDraggingZone = null;
            if (_floorMapDidMoveDuringDrag) SaveFloorMapLayout();
            e.Handled = true;
        };

        // Bottom-right Resize Grip (visible in Edit Mode)
        var resizeGrip = new Border
        {
            Width = 18,
            Height = 18,
            CornerRadius = new CornerRadius(4, 0, 12, 0),
            Background = BrushFromHex(borderHex),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Cursor = Cursors.SizeNWSE,
            Visibility = IsFloorMapEditMode ? Visibility.Visible : Visibility.Collapsed,
            ToolTip = "Kéo để thay đổi kích thước khu vực"
        };

        resizeGrip.MouseLeftButtonDown += (s, e) =>
        {
            if (!IsFloorMapEditMode) return;
            _floorMapDraggingElement = root;
            _floorMapDraggingZone = zone;
            _floorMapDraggingPcId = null;
            _floorMapResizingZone = true;
            _floorMapDidMoveDuringDrag = false;
            _floorMapDragStartCanvasPoint = e.GetPosition(FloorMapCanvas);
            _floorMapDragOrigWidth = root.Width;
            _floorMapDragOrigHeight = root.Height;
            resizeGrip.CaptureMouse();
            e.Handled = true;
        };

        resizeGrip.MouseMove += (s, e) =>
        {
            if (_floorMapDraggingElement != root || !_floorMapResizingZone) return;
            var pos = e.GetPosition(FloorMapCanvas);
            var dx = pos.X - _floorMapDragStartCanvasPoint.X;
            var dy = pos.Y - _floorMapDragStartCanvasPoint.Y;
            if (Math.Abs(dx) > 2 || Math.Abs(dy) > 2) _floorMapDidMoveDuringDrag = true;

            var newW = SnapToGrid(Math.Max(180, _floorMapDragOrigWidth + dx));
            var newH = SnapToGrid(Math.Max(140, _floorMapDragOrigHeight + dy));
            root.Width = newW;
            root.Height = newH;
            zone.Width = newW;
            zone.Height = newH;
        };

        resizeGrip.MouseLeftButtonUp += (s, e) =>
        {
            if (_floorMapDraggingElement != root || !_floorMapResizingZone) return;
            resizeGrip.ReleaseMouseCapture();
            _floorMapDraggingElement = null;
            _floorMapDraggingZone = null;
            _floorMapResizingZone = false;
            if (_floorMapDidMoveDuringDrag) SaveFloorMapLayout();
            e.Handled = true;
        };

        grid.Children.Add(headerPill);
        grid.Children.Add(resizeGrip);
        root.Child = grid;
        return root;
    }

    private void SyncFloorMapMachineCards()
    {
        if (FloorMapCanvas is null) return;

        var activeIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var layoutDirty = false;
        var autoIndex = _floorMapLayout.Machines.Count;

        foreach (var row in _machineRows)
        {
            var key = string.IsNullOrWhiteSpace(row.Id) ? row.Name : row.Id;
            activeIds.Add(key);

            if (!_floorMapLayout.Machines.TryGetValue(key, out var pos))
            {
                // Auto-place neatly in a grid inside first zone area
                var col = autoIndex % 6;
                var r = autoIndex / 6;
                pos = new FloorMapPosition
                {
                    X = SnapToGrid(40 + col * (FloorMapCardWidth + 16)),
                    Y = SnapToGrid(60 + r * (FloorMapCardHeight + 16))
                };
                _floorMapLayout.Machines[key] = pos;
                autoIndex++;
                layoutDirty = true;
            }

            if (_floorMapMachineCards.TryGetValue(key, out var existingCard))
            {
                existingCard.DataContext = row;
                Canvas.SetLeft(existingCard, pos.X);
                Canvas.SetTop(existingCard, pos.Y);
            }
            else
            {
                var card = CreateFloorMapMachineCard(key, row);
                _floorMapMachineCards[key] = card;
                Canvas.SetLeft(card, pos.X);
                Canvas.SetTop(card, pos.Y);
                Panel.SetZIndex(card, 10);
                FloorMapCanvas.Children.Add(card);
            }
        }

        // Remove cards no longer in filtered _machineRows
        var toRemove = _floorMapMachineCards.Keys.Where(k => !activeIds.Contains(k)).ToList();
        foreach (var key in toRemove)
        {
            FloorMapCanvas.Children.Remove(_floorMapMachineCards[key]);
            _floorMapMachineCards.Remove(key);
        }

        if (layoutDirty)
        {
            SaveFloorMapLayout();
        }
    }

    private Border CreateFloorMapMachineCard(string pcKey, MachineRow row)
    {
        var card = new Border
        {
            Width = FloorMapCardWidth,
            Height = FloorMapCardHeight,
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1.5),
            Padding = new Thickness(9, 7, 9, 7),
            Cursor = IsFloorMapEditMode ? Cursors.SizeAll : Cursors.Hand,
            DataContext = row,
            Effect = new DropShadowEffect
            {
                BlurRadius = 8,
                ShadowDepth = 2,
                Opacity = 0.08,
                Color = Color.FromRgb(0x0F, 0x17, 0x2A)
            }
        };

        // Card dynamic style reacting to Status, Low Time, Admin, Selected
        var cardStyle = new Style(typeof(Border));
        cardStyle.Setters.Add(new Setter(Border.BackgroundProperty, BrushFromHex("#F1F5F9")));
        cardStyle.Setters.Add(new Setter(Border.BorderBrushProperty, BrushFromHex("#CBD5E1")));

        void AddCardTrigger(string prop, object val, string bgHex, string borderHex, double? thickness = null)
        {
            var t = new DataTrigger { Binding = new Binding(prop), Value = val };
            t.Setters.Add(new Setter(Border.BackgroundProperty, BrushFromHex(bgHex)));
            t.Setters.Add(new Setter(Border.BorderBrushProperty, BrushFromHex(borderHex)));
            if (thickness.HasValue)
            {
                t.Setters.Add(new Setter(Border.BorderThicknessProperty, new Thickness(thickness.Value)));
            }
            cardStyle.Triggers.Add(t);
        }

        AddCardTrigger("StatusCode", "ONLINE", "#ECFDF5", "#6EE7B7");
        AddCardTrigger("StatusCode", "LOCKED", "#ECFDF5", "#6EE7B7");
        AddCardTrigger("StatusCode", "IN_USE", "#EFF6FF", "#93C5FD");
        AddCardTrigger("StatusCode", "BOOTING", "#FEFCE8", "#FDE047");
        AddCardTrigger("IsAdminSession", true, "#FEF9C3", "#EAB308");
        AddCardTrigger("RemainingTimeAlertLevel", "Warning", "#FEF3C7", "#F59E0B", 2.0);
        AddCardTrigger("RemainingTimeAlertLevel", "Critical", "#FEE2E2", "#EF4444", 2.0);
        AddCardTrigger("IsSelected", true, "#DBEAFE", "#2563EB", 2.2);
        card.Style = cardStyle;

        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // Row 0: PC Name + Service/Food Badge
        var topRow = new Grid();
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var nameText = new TextBlock
        {
            FontSize = 13,
            FontWeight = FontWeights.Bold,
            Foreground = BrushFromHex("#0F172A"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        nameText.SetBinding(TextBlock.TextProperty, new Binding("Name"));
        Grid.SetColumn(nameText, 0);

        // Food / Service Badge (visible when customer ordered food/service)
        var serviceBadge = new Border
        {
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(5, 1, 5, 1),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0, 0, 0)
        };
        var svcBadgeStyle = new Style(typeof(Border));
        svcBadgeStyle.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Collapsed));
        var svcDebtTrigger = new DataTrigger { Binding = new Binding("HasServiceDebtHighlight"), Value = true };
        svcDebtTrigger.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Visible));
        svcDebtTrigger.Setters.Add(new Setter(Border.BackgroundProperty, BrushFromHex("#CCFBF1")));
        svcDebtTrigger.Setters.Add(new Setter(Border.BorderBrushProperty, BrushFromHex("#5EEAD4")));
        svcBadgeStyle.Triggers.Add(svcDebtTrigger);
        var svcPendingTrigger = new DataTrigger { Binding = new Binding("HasPendingClientServiceOrderHighlight"), Value = true };
        svcPendingTrigger.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Visible));
        svcPendingTrigger.Setters.Add(new Setter(Border.BackgroundProperty, BrushFromHex("#F3E8FF")));
        svcPendingTrigger.Setters.Add(new Setter(Border.BorderBrushProperty, BrushFromHex("#C084FC")));
        svcBadgeStyle.Triggers.Add(svcPendingTrigger);
        serviceBadge.Style = svcBadgeStyle;

        var svcText = new TextBlock
        {
            FontSize = 10,
            FontWeight = FontWeights.Bold,
            Foreground = BrushFromHex("#0F766E"),
            VerticalAlignment = VerticalAlignment.Center
        };
        svcText.SetBinding(TextBlock.TextProperty, new Binding("ServiceAmountText"));
        serviceBadge.Child = svcText;
        Grid.SetColumn(serviceBadge, 1);

        topRow.Children.Add(nameText);
        topRow.Children.Add(serviceBadge);
        Grid.SetRow(topRow, 0);

        // Row 1: UserName + VIP tag
        var midStack = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 3, 0, 2)
        };
        var userText = new TextBlock
        {
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = BrushFromHex("#334155"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 88,
            VerticalAlignment = VerticalAlignment.Center
        };
        userText.SetBinding(TextBlock.TextProperty, new Binding("UserName"));

        var vipBadge = new Border
        {
            Background = BrushFromHex("#FEF3C7"),
            BorderBrush = BrushFromHex("#FDE68A"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(4, 0, 4, 0),
            Margin = new Thickness(4, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = "VIP", FontSize = 9, FontWeight = FontWeights.Bold, Foreground = BrushFromHex("#B45309") }
        };
        var vipStyle = new Style(typeof(Border));
        vipStyle.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Collapsed));
        var vipTrigger = new DataTrigger { Binding = new Binding("IsVipSession"), Value = true };
        vipTrigger.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Visible));
        vipStyle.Triggers.Add(vipTrigger);
        vipBadge.Style = vipStyle;

        midStack.Children.Add(userText);
        midStack.Children.Add(vipBadge);
        Grid.SetRow(midStack, 1);

        // Row 2: Remaining time + Money
        var bottomRow = new Grid();
        bottomRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bottomRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var remainText = new TextBlock
        {
            FontSize = 11,
            FontWeight = FontWeights.Bold,
            Foreground = BrushFromHex("#2563EB"),
            VerticalAlignment = VerticalAlignment.Center
        };
        remainText.SetBinding(TextBlock.TextProperty, new Binding("RemainingText"));
        var remainStyle = new Style(typeof(TextBlock));
        remainStyle.Setters.Add(new Setter(TextBlock.ForegroundProperty, BrushFromHex("#2563EB")));
        var warnRem = new DataTrigger { Binding = new Binding("RemainingTimeAlertLevel"), Value = "Warning" };
        warnRem.Setters.Add(new Setter(TextBlock.ForegroundProperty, BrushFromHex("#B45309")));
        remainStyle.Triggers.Add(warnRem);
        var critRem = new DataTrigger { Binding = new Binding("RemainingTimeAlertLevel"), Value = "Critical" };
        critRem.Setters.Add(new Setter(TextBlock.ForegroundProperty, BrushFromHex("#DC2626")));
        remainStyle.Triggers.Add(critRem);
        remainText.Style = remainStyle;
        Grid.SetColumn(remainText, 0);

        var moneyText = new TextBlock
        {
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = BrushFromHex("#475569"),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };
        moneyText.SetBinding(TextBlock.TextProperty, new Binding("MoneyText"));
        Grid.SetColumn(moneyText, 1);

        bottomRow.Children.Add(remainText);
        bottomRow.Children.Add(moneyText);
        Grid.SetRow(bottomRow, 2);

        layout.Children.Add(topRow);
        layout.Children.Add(midStack);
        layout.Children.Add(bottomRow);
        card.Child = layout;

        // Tooltip
        var tipPanel = new StackPanel();
        var tipName = new TextBlock { FontWeight = FontWeights.Bold, FontSize = 13 };
        tipName.SetBinding(TextBlock.TextProperty, new Binding("Name"));
        var tipStatus = new TextBlock { FontWeight = FontWeights.SemiBold, FontSize = 12 };
        tipStatus.SetBinding(TextBlock.TextProperty, new Binding("StatusText"));
        var tipGroup = new TextBlock { FontSize = 11.5 };
        tipGroup.SetBinding(TextBlock.TextProperty, new Binding("GroupName") { StringFormat = "Nhóm: {0}" });
        var tipSvc = new TextBlock { FontSize = 11.5 };
        tipSvc.SetBinding(TextBlock.TextProperty, new Binding("ServiceAmountText") { StringFormat = "Tiền dịch vụ: {0}" });
        tipPanel.Children.Add(tipName);
        tipPanel.Children.Add(tipStatus);
        tipPanel.Children.Add(tipGroup);
        tipPanel.Children.Add(tipSvc);
        card.ToolTip = tipPanel;

        // Mouse interactions: Drag in Edit Mode, Select / DoubleClick / ContextMenu in Normal Mode
        card.MouseLeftButtonDown += (s, e) =>
        {
            if (card.DataContext is MachineRow currentRow)
            {
                SelectMachineCardRow(currentRow);
            }

            if (IsFloorMapEditMode)
            {
                _floorMapDraggingElement = card;
                _floorMapDraggingPcId = pcKey;
                _floorMapDraggingZone = null;
                _floorMapResizingZone = false;
                _floorMapDidMoveDuringDrag = false;
                _floorMapDragStartCanvasPoint = e.GetPosition(FloorMapCanvas);
                _floorMapDragOrigLeft = Canvas.GetLeft(card);
                _floorMapDragOrigTop = Canvas.GetTop(card);
                Panel.SetZIndex(card, 50);
                card.CaptureMouse();
                e.Handled = true;
                return;
            }

            if (e.ClickCount == 2)
            {
                MachinesDataGrid_MouseDoubleClick(MachinesDataGrid, e);
                e.Handled = true;
            }
        };

        card.MouseMove += (s, e) =>
        {
            if (_floorMapDraggingElement != card || _floorMapDraggingPcId != pcKey) return;
            var pos = e.GetPosition(FloorMapCanvas);
            var dx = pos.X - _floorMapDragStartCanvasPoint.X;
            var dy = pos.Y - _floorMapDragStartCanvasPoint.Y;
            if (Math.Abs(dx) > 2 || Math.Abs(dy) > 2) _floorMapDidMoveDuringDrag = true;

            var newLeft = SnapToGrid(Math.Max(0, Math.Min(FloorMapCanvas.Width - FloorMapCardWidth, _floorMapDragOrigLeft + dx)));
            var newTop = SnapToGrid(Math.Max(0, Math.Min(FloorMapCanvas.Height - FloorMapCardHeight, _floorMapDragOrigTop + dy)));
            Canvas.SetLeft(card, newLeft);
            Canvas.SetTop(card, newTop);
            _floorMapLayout.Machines[pcKey] = new FloorMapPosition { X = newLeft, Y = newTop };
        };

        card.MouseLeftButtonUp += (s, e) =>
        {
            if (_floorMapDraggingElement != card || _floorMapDraggingPcId != pcKey) return;
            card.ReleaseMouseCapture();
            Panel.SetZIndex(card, 10);
            _floorMapDraggingElement = null;
            _floorMapDraggingPcId = null;
            if (_floorMapDidMoveDuringDrag) SaveFloorMapLayout();
            e.Handled = true;
        };

        card.MouseRightButtonDown += (s, e) =>
        {
            if (card.DataContext is MachineRow currentRow)
            {
                MachineIconCard_MouseRightButtonDown(card, e);
            }
        };

        return card;
    }

    private static double SnapToGrid(double value) =>
        Math.Round(value / FloorMapGridSnap) * FloorMapGridSnap;

    private void FloorMapEditModeCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (!_floorMapInitialized) return;
        RenderFloorMapZones();
        foreach (var card in _floorMapMachineCards.Values)
        {
            card.Cursor = IsFloorMapEditMode ? Cursors.SizeAll : Cursors.Hand;
        }
    }

    private void FloorMapZoomSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (FloorMapScaleTransform is null) return;
        var scale = Math.Round(e.NewValue, 2);
        FloorMapScaleTransform.ScaleX = scale;
        FloorMapScaleTransform.ScaleY = scale;
        if (FloorMapZoomTextBlock is not null)
        {
            FloorMapZoomTextBlock.Text = $"{Math.Round(scale * 100)}%";
        }
    }

    private void FloorMapAddZoneButton_Click(object sender, RoutedEventArgs e)
    {
        var name = PromptSimpleInputDialog("Thêm khu vực mới", "Nhập tên khu vực (VD: Khu VIP 2, Khu FPS, Phòng Stream):", "Khu mới");
        if (string.IsNullOrWhiteSpace(name)) return;

        var paletteKeys = new[] { "blue", "amber", "pink", "purple", "emerald" };
        var colorKey = paletteKeys[_floorMapLayout.Zones.Count % paletteKeys.Length];
        var offset = (_floorMapLayout.Zones.Count % 4) * 40;

        _floorMapLayout.Zones.Add(new FloorMapZoneConfig
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = name.Trim(),
            ColorKey = colorKey,
            X = SnapToGrid(40 + offset),
            Y = SnapToGrid(40 + offset),
            Width = 420,
            Height = 260
        });

        if (FloorMapEditModeCheckBox is not null)
        {
            FloorMapEditModeCheckBox.IsChecked = true;
        }

        SaveFloorMapLayout();
        RenderFloorMapZones();
    }

    private void RenameFloorMapZone(FloorMapZoneConfig zone)
    {
        var newName = PromptSimpleInputDialog("Đổi tên khu vực", "Tên khu vực mới:", zone.Name);
        if (string.IsNullOrWhiteSpace(newName)) return;
        zone.Name = newName.Trim();
        SaveFloorMapLayout();
        RenderFloorMapZones();
    }

    private void DeleteFloorMapZone(FloorMapZoneConfig zone)
    {
        var confirm = MessageBox.Show(
            this,
            $"Xóa khung khu vực \"{zone.Name}\"?\n(Các máy trạm bên trong vẫn được giữ nguyên.)",
            "Xóa khu vực",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;

        _floorMapLayout.Zones.Remove(zone);
        SaveFloorMapLayout();
        RenderFloorMapZones();
    }

    private void FloorMapAutoArrangeButton_Click(object sender, RoutedEventArgs e)
    {
        var grouped = _machineRows
            .GroupBy(r => string.IsNullOrWhiteSpace(r.GroupName) ? "Mặc định" : r.GroupName)
            .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .ToList();

        double curY = 40;
        foreach (var group in grouped)
        {
            var list = group.OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToList();
            const int perRow = 6;
            for (int i = 0; i < list.Count; i++)
            {
                var row = list[i];
                var key = string.IsNullOrWhiteSpace(row.Id) ? row.Name : row.Id;
                var col = i % perRow;
                var rIdx = i / perRow;
                _floorMapLayout.Machines[key] = new FloorMapPosition
                {
                    X = SnapToGrid(40 + col * (FloorMapCardWidth + 16)),
                    Y = SnapToGrid(curY + rIdx * (FloorMapCardHeight + 16))
                };
            }

            var rowsCount = (int)Math.Ceiling(list.Count / (double)perRow);
            curY += rowsCount * (FloorMapCardHeight + 16) + 40;
        }

        SaveFloorMapLayout();
        SyncFloorMapMachineCards();
    }

    private string? PromptSimpleInputDialog(string title, string prompt, string defaultValue)
    {
        var dlg = new Window
        {
            Title = title,
            Width = 380,
            Height = 175,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize,
            Owner = this,
            Background = Brushes.White
        };

        var panel = new StackPanel { Margin = new Thickness(16) };
        panel.Children.Add(new TextBlock { Text = prompt, FontSize = 12.5, Foreground = BrushFromHex("#334155"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) });
        var tb = new TextBox { Text = defaultValue, Height = 34, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(8, 0, 8, 0), FontSize = 13 };
        tb.SelectAll();
        panel.Children.Add(tb);

        var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        var cancelBtn = new Button { Content = "Hủy", Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(0, 0, 8, 0), IsCancel = true };
        var okBtn = new Button { Content = "Đồng ý", Padding = new Thickness(14, 6, 14, 6), IsDefault = true };
        okBtn.Click += (_, _) => { dlg.DialogResult = true; dlg.Close(); };
        btns.Children.Add(cancelBtn);
        btns.Children.Add(okBtn);
        panel.Children.Add(btns);

        dlg.Content = panel;
        dlg.Loaded += (_, _) => tb.Focus();
        return dlg.ShowDialog() == true ? tb.Text : null;
    }
}
