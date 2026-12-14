using System;
using System.Text.RegularExpressions;
using Windows.System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Data;
using Windows.UI.Xaml.Documents;

namespace Group10
{
    // Renders message text with web addresses as tappable links. The TextBlock's Tag supplies the
    // link brush so it can follow the app theme through a ThemeResource.
    public static class LinkText
    {
        private static readonly Regex UrlPattern = new Regex(@"\b(?:https?://|www\.)[^\s<>""]+", RegexOptions.IgnoreCase);
        private static readonly char[] TrailingPunctuation = { '.', ',', '!', '?', ';', ':', ')', ']', '}', '\'', '"' };

        // Returns true when the link was handled inside the app; otherwise it opens in the browser.
        public static Func<Uri, bool> LinkClicked { get; set; }

        public static readonly DependencyProperty TextProperty = DependencyProperty.RegisterAttached(
            "Text", typeof(string), typeof(LinkText), new PropertyMetadata(null, OnTextChanged));

        public static string GetText(DependencyObject element)
        {
            return (string)element.GetValue(TextProperty);
        }

        public static void SetText(DependencyObject element, string value)
        {
            element.SetValue(TextProperty, value);
        }

        private static void OnTextChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
        {
            var block = sender as TextBlock;
            if (block == null) return;
            block.Inlines.Clear();
            var text = e.NewValue as string;
            if (string.IsNullOrEmpty(text)) return;

            var position = 0;
            foreach (Match match in UrlPattern.Matches(text))
            {
                var address = match.Value.TrimEnd(TrailingPunctuation);
                Uri uri;
                if (!Uri.TryCreate(address.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? "http://" + address : address, UriKind.Absolute, out uri)) continue;
                if (match.Index > position) block.Inlines.Add(new Run { Text = text.Substring(position, match.Index - position) });
                block.Inlines.Add(CreateLink(block, address, uri));
                position = match.Index + address.Length;
            }
            if (position < text.Length) block.Inlines.Add(new Run { Text = text.Substring(position) });
        }

        private static Hyperlink CreateLink(TextBlock block, string address, Uri uri)
        {
            var link = new Hyperlink();
            link.Inlines.Add(new Run { Text = address });
            BindingOperations.SetBinding(link, TextElement.ForegroundProperty, new Binding { Source = block, Path = new PropertyPath("Tag") });
            link.Click += async (sender, e) =>
            {
                var handler = LinkClicked;
                if (handler != null && handler(uri)) return;
                try
                {
                    await Launcher.LaunchUriAsync(uri);
                }
                catch (Exception exception)
                {
                    Diagnostics.Error("Link could not be opened.", exception);
                }
            };
            return link;
        }
    }
}
