using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Media;

namespace Server.Admin.App.Models;

public class SupportMessageDto
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("pcId")]
    public string PcId { get; set; } = string.Empty;

    [JsonPropertyName("pcName")]
    public string PcName { get; set; } = string.Empty;

    [JsonPropertyName("sentBy")]
    public string SentBy { get; set; } = string.Empty;

    [JsonPropertyName("direction")]
    public string Direction { get; set; } = string.Empty;

    public string DirectionText => Direction == "CLIENT" ? "Đến Admin" : "Đến Client";

    [JsonPropertyName("category")]
    public string Category { get; set; } = string.Empty;

    [JsonPropertyName("message")]
    public string Message { get; set; } = string.Empty;

    [JsonPropertyName("isRead")]
    public bool IsRead { get; set; }

    [JsonPropertyName("createdAt")]
    public DateTime CreatedAt { get; set; }

    public string SentAtString => CreatedAt == default
        ? string.Empty
        : CreatedAt.ToLocalTime().ToString("HH:mm");
}

public sealed class SupportUnreadCountDto
{
    [JsonPropertyName("count")]
    public int Count { get; set; }
}

public sealed class SupportThreadSummaryDto
{
    [JsonPropertyName("pcId")]
    public string PcId { get; set; } = string.Empty;

    [JsonPropertyName("pcName")]
    public string PcName { get; set; } = string.Empty;

    [JsonPropertyName("unreadCount")]
    public int UnreadCount { get; set; }

    [JsonPropertyName("lastMessage")]
    public SupportMessageDto? LastMessage { get; set; }
}

public sealed class ChatConversationSidebarItem : ObservableObject
{
    private string _pcId = string.Empty;
    public string PcId { get => _pcId; set => SetProperty(ref _pcId, value); }

    private string _pcName = string.Empty;
    public string PcName { get => _pcName; set => SetProperty(ref _pcName, value); }

    private string _shortCode = "PC";
    public string ShortCode { get => _shortCode; set => SetProperty(ref _shortCode, value); }

    private Brush _avatarBrush = Brushes.RoyalBlue;
    public Brush AvatarBrush { get => _avatarBrush; set => SetProperty(ref _avatarBrush, value); }

    private string _statusCode = "OFFLINE";
    public string StatusCode
    {
        get => _statusCode;
        set
        {
            if (SetProperty(ref _statusCode, value))
            {
                OnPropertyChanged(nameof(IsOnline));
                OnPropertyChanged(nameof(OnlineDotBrush));
            }
        }
    }

    private string _statusText = string.Empty;
    public string StatusText { get => _statusText; set => SetProperty(ref _statusText, value); }

    private string _userName = "-";
    public string UserName { get => _userName; set => SetProperty(ref _userName, value); }

    private bool _isVipSession;
    public bool IsVipSession { get => _isVipSession; set => SetProperty(ref _isVipSession, value); }

    private string _lastMessagePreview = "Chưa có tin nhắn";
    public string LastMessagePreview { get => _lastMessagePreview; set => SetProperty(ref _lastMessagePreview, value); }

    private DateTime? _lastMessageAt;
    public DateTime? LastMessageAt
    {
        get => _lastMessageAt;
        set
        {
            if (SetProperty(ref _lastMessageAt, value))
            {
                OnPropertyChanged(nameof(HasMessages));
                OnPropertyChanged(nameof(LastMessageTimeText));
                OnPropertyChanged(nameof(TimeVisibility));
                OnPropertyChanged(nameof(PreviewBrush));
            }
        }
    }

    private int _unreadCount;
    public int UnreadCount
    {
        get => _unreadCount;
        set
        {
            if (SetProperty(ref _unreadCount, value))
            {
                OnPropertyChanged(nameof(HasUnread));
                OnPropertyChanged(nameof(UnreadBadgeVisibility));
                OnPropertyChanged(nameof(PreviewWeight));
                OnPropertyChanged(nameof(PreviewBrush));
            }
        }
    }

    private bool _isSelected;
    public bool IsSelected { get => _isSelected; set => SetProperty(ref _isSelected, value); }

    public bool IsOnline => !string.Equals(StatusCode, "OFFLINE", StringComparison.OrdinalIgnoreCase);

    public Brush OnlineDotBrush => IsOnline
        ? new SolidColorBrush(Color.FromRgb(0x10, 0xB9, 0x81))
        : new SolidColorBrush(Color.FromRgb(0x94, 0xA3, 0xB8));

    public bool HasMessages => LastMessageAt.HasValue;

    public string LastMessageTimeText => LastMessageAt.HasValue
        ? LastMessageAt.Value.ToLocalTime().ToString("HH:mm")
        : string.Empty;

    public Visibility TimeVisibility => HasMessages ? Visibility.Visible : Visibility.Collapsed;

    public bool HasUnread => UnreadCount > 0;

    public Visibility UnreadBadgeVisibility => UnreadCount > 0 ? Visibility.Visible : Visibility.Collapsed;

    public FontWeight PreviewWeight => HasUnread ? FontWeights.SemiBold : FontWeights.Normal;

    public Brush PreviewBrush => HasUnread
        ? new SolidColorBrush(Color.FromRgb(0x0F, 0x17, 0x2A))
        : HasMessages
            ? new SolidColorBrush(Color.FromRgb(0x47, 0x55, 0x69))
            : new SolidColorBrush(Color.FromRgb(0x94, 0xA3, 0xB8));
}

public sealed class ChatBubbleItem
{
    public string Id { get; set; } = string.Empty;
    public string Direction { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public string SentBy { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }
    public string SentAtString => CreatedAt == default ? string.Empty : CreatedAt.ToLocalTime().ToString("HH:mm");
    public bool ShowDivider { get; set; }
    public string DividerText { get; set; } = string.Empty;
    public Visibility DividerVisibility => ShowDivider ? Visibility.Visible : Visibility.Collapsed;
}
