using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RssReader.ViewModels;

namespace RssReader;

/// <summary>
/// メインコンテンツページ
/// </summary>
public sealed partial class MainPage : Page
{
    public MainPageViewModel ViewModel { get; } = new();

    public MainPage()
    {
        InitializeComponent();
        Loaded += MainPage_Loaded;
    }

    private async void MainPage_Loaded(object sender, RoutedEventArgs e)
    {
        try
        {
            // 起動時に自動でフィードを取得
            if (ViewModel.DisplayedItems.Count == 0 && !ViewModel.IsLoading)
            {
                await ViewModel.LoadFeedsAsync();
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Error on MainPage_Loaded: {ex.Message}");
        }
    }

    private async void OnCardClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is Button { Tag: Uri item })
            {
                await ViewModel.OpenArticleAsync(item);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Error opening article: {ex.Message}");
        }
    }

    private void OnRemoveFeedConfirmClick(object sender, RoutedEventArgs e)
    {
        // 削除自体は Command で実行されるので、Flyout を閉じるだけ
        RemoveFeedFlyout.Hide();
    }

    private void OnRemoveFeedCancelClick(object sender, RoutedEventArgs e)
    {
        RemoveFeedFlyout.Hide();
    }
}
