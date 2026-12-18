using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Media;
using Grpc.Core;
using Grpc.Net.Client;
using GrpcLibrary.Protos;
using LibraryService = GrpcLibrary.Protos.LibraryService;

namespace GrpcLibrary.WpfClient;

public partial class MainWindow : Window
{
    private readonly ObservableCollection<Book> _catalog = new();
    private readonly ObservableCollection<string> _searchLines = new();

    private GrpcChannel? _channel;
    private LibraryService.LibraryServiceClient? _client;
    private AsyncDuplexStreamingCall<SearchRequest, SearchResponse>? _searchCall;

    public MainWindow()
    {
        InitializeComponent();
        CatalogGrid.ItemsSource = _catalog;
        SearchResultsList.ItemsSource = _searchLines;
    }

    private async void ConnectButton_Click(object sender, RoutedEventArgs e)
    {
        var address = ServerAddressBox.Text.Trim();

        ConnectButton.IsEnabled = false;
        StatusText.Text = "Подключение…";
        StatusText.Foreground = Brushes.DimGray;

        try
        {
            ResetConnection();

            _channel = GrpcChannel.ForAddress(address);
            _client = new LibraryService.LibraryServiceClient(_channel);

            // Пробный унарный вызов с дедлайном 5 секунд: проверяем, что сервер отвечает.
            await _client.GetBookAsync(
                new GetBookRequest { Id = 1 },
                deadline: DateTime.UtcNow.AddSeconds(5));

            Tabs.IsEnabled = true;
            StatusText.Text = $"Подключено: {address}";
            StatusText.Foreground = Brushes.DarkGreen;
        }
        catch (RpcException ex)
        {
            ResetConnection();
            Tabs.IsEnabled = false;
            StatusText.Text = $"Ошибка: {ex.StatusCode} — {ex.Status.Detail}";
            StatusText.Foreground = Brushes.DarkRed;
        }
        catch (Exception ex)
        {
            ResetConnection();
            Tabs.IsEnabled = false;
            StatusText.Text = $"Ошибка: {ex.Message}";
            StatusText.Foreground = Brushes.DarkRed;
        }
        finally
        {
            ConnectButton.IsEnabled = true;
        }
    }

    private void ResetConnection()
    {
        _searchCall?.Dispose();
        _searchCall = null;
        _client = null;
        _channel?.Dispose();
        _channel = null;
    }

    private async void GetBookButton_Click(object sender, RoutedEventArgs e)
    {
        if (_client is null)
        {
            return;
        }

        if (!int.TryParse(BookIdBox.Text.Trim(), out var id))
        {
            BookDetailsText.Text = "Введите целое число — идентификатор книги.";
            return;
        }

        try
        {
            var book = await _client.GetBookAsync(new GetBookRequest { Id = id });
            BookDetailsText.Text =
                $"ID: {book.Id}\n" +
                $"Название: «{book.Title}»\n" +
                $"Автор: {book.Author}\n" +
                $"Год: {book.Year}\n" +
                $"ISBN: {book.Isbn}";
        }
        catch (RpcException ex) when (ex.StatusCode == StatusCode.NotFound)
        {
            BookDetailsText.Text = $"Книга не найдена: {ex.Status.Detail}";
        }
        catch (RpcException ex)
        {
            BookDetailsText.Text = $"Ошибка gRPC: {ex.StatusCode} — {ex.Status.Detail}";
        }
    }

    private void Window_Closed(object? sender, EventArgs e)
    {
        ResetConnection();
    }
    private async void ListBooksButton_Click(object sender, RoutedEventArgs e)
    {
        if (_client is null)
        {
            return;
        }

        _catalog.Clear();

        var request = new ListBooksRequest
        {
            AuthorContains = AuthorFilterBox.Text.Trim(),
            YearFrom = int.TryParse(YearFromBox.Text.Trim(), out var from) ? from : 0,
            YearTo = int.TryParse(YearToBox.Text.Trim(), out var to) ? to : 0
        };

        try
        {
            using var call = _client.ListBooks(request);

            await foreach (var book in call.ResponseStream.ReadAllAsync())
            {
                _catalog.Add(book);
                if (_catalog.Count == 1)
                {
                    CatalogGrid.ScrollIntoView(book);
                }
            }
        }
        catch (RpcException ex)
        {
            MessageBox.Show(
                this,
                $"Ошибка gRPC: {ex.StatusCode} — {ex.Status.Detail}",
                "Каталог",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }
    private async void ImportButton_Click(object sender, RoutedEventArgs e)
    {
        if (_client is null)
        {
            return;
        }

        var books = ParseBooks(ImportTextBox.Text);
        if (books.Count == 0)
        {
            ImportResultText.Text = "Нет строк для импорта.";
            return;
        }

        try
        {
            using var call = _client.ImportBooks();

            foreach (var book in books)
            {
                await call.RequestStream.WriteAsync(book);
            }

            // Сообщаем серверу, что запросов больше не будет.
            await call.RequestStream.CompleteAsync();

            // Дожидаемся единственного ответа сервера.
            var result = await call.ResponseAsync;

            ImportResultText.Text =
                $"Отправлено: {books.Count}, добавлено: {result.Added}, " +
                $"пропущено: {result.Skipped}. " +
                $"Новые ID: {string.Join(", ", result.AddedIds)}";
        }
        catch (RpcException ex)
        {
            ImportResultText.Text = $"Ошибка gRPC: {ex.StatusCode} — {ex.Status.Detail}";
        }
    }

    private static List<Book> ParseBooks(string text)
    {
        var books = new List<Book>();

        foreach (var rawLine in text.Split(
                     new[] { '\r', '\n' },
                     StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = rawLine.Split(';');

            var author = parts.Length > 0 ? parts[0].Trim() : string.Empty;
            var title = parts.Length > 1 ? parts[1].Trim() : string.Empty;
            var year = parts.Length > 2 && int.TryParse(parts[2].Trim(), out var value)
                ? value
                : 0;

            books.Add(new Book
            {
                Author = author,
                Title = title,
                Year = year
            });
        }

        return books;
    }
    private async void SearchButton_Click(object sender, RoutedEventArgs e)
    {
        if (_client is null)
        {
            return;
        }

        var query = SearchQueryBox.Text.Trim();
        if (query.Length == 0)
        {
            return;
        }

        try
        {
            if (_searchCall is null)
            {
                _searchCall = _client.SearchBooks();
                _ = ReadSearchResponsesAsync(_searchCall);
            }

            await _searchCall.RequestStream.WriteAsync(new SearchRequest { Query = query });
        }
        catch (Exception ex)
        {
            _searchCall?.Dispose();
            _searchCall = null;
            _searchLines.Add($"Ошибка отправки запроса: {ex.Message}");
        }
    }

    private async Task ReadSearchResponsesAsync(
        AsyncDuplexStreamingCall<SearchRequest, SearchResponse> call)
    {
        try
        {
            await foreach (var response in call.ResponseStream.ReadAllAsync())
            {
                if (response.Books.Count == 0)
                {
                    _searchLines.Add($"«{response.Query}» — ничего не найдено");
                    continue;
                }

                _searchLines.Add($"«{response.Query}» — найдено книг: {response.Books.Count}");
                foreach (var book in response.Books)
                {
                    _searchLines.Add($"    {book.Author} — «{book.Title}», {book.Year} г.");
                }
            }
        }
        catch (RpcException ex) when (ex.StatusCode == StatusCode.Cancelled)
        {
            // Поток отменён при закрытии окна или сбросе подключения — штатная ситуация.
        }
        catch (Exception ex)
        {
            _searchLines.Add($"Поток поиска завершён с ошибкой: {ex.Message}");
        }
    }
    private async void AddBookButton_Click(object sender, RoutedEventArgs e)
    {
        if (_client is null)
        {
            return;
        }

        if (!int.TryParse(AddYearBox.Text.Trim(), out var year))
        {
            AddBookStatusText.Foreground = Brushes.DarkRed;
            AddBookStatusText.Text = "Некорректные данные: введите год числом (1450–2100).";
            return;
        }

        var book = new Book
        {
            Author = AddAuthorBox.Text.Trim(),
            Title = AddTitleBox.Text.Trim(),
            Year = year,
            Isbn = AddIsbnBox.Text.Trim()
        };

        try
        {
            var created = await _client.AddBookAsync(book);
            AddBookStatusText.Foreground = Brushes.DarkGreen;
            AddBookStatusText.Text = $"Книга добавлена! Присвоен ID = {created.Id} («{created.Title}»).";
            AddAuthorBox.Clear();
            AddTitleBox.Clear();
            AddYearBox.Clear();
            AddIsbnBox.Clear();
        }
        catch (RpcException ex) when (ex.StatusCode == StatusCode.InvalidArgument)
        {
            AddBookStatusText.Foreground = Brushes.DarkRed;
            AddBookStatusText.Text = $"Ошибка валидации: {ex.Status.Detail}";
        }
        catch (RpcException ex) when (ex.StatusCode == StatusCode.AlreadyExists)
        {
            AddBookStatusText.Foreground = Brushes.DarkOrange;
            AddBookStatusText.Text = $"Дубликат ISBN: {ex.Status.Detail}";
        }
        catch (RpcException ex)
        {
            AddBookStatusText.Foreground = Brushes.DarkRed;
            AddBookStatusText.Text = $"Ошибка gRPC: {ex.StatusCode} — {ex.Status.Detail}";
        }
    }
}