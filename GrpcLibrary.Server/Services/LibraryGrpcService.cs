using Grpc.Core;
using GrpcLibrary.Protos;

namespace GrpcLibrary.Server.Services;

public class LibraryGrpcService : LibraryService.LibraryServiceBase
{
    private readonly LibraryStore _store;
    private readonly ILogger<LibraryGrpcService> _logger;

    public LibraryGrpcService(LibraryStore store, ILogger<LibraryGrpcService> logger)
    {
        _store = store;
        _logger = logger;
    }

    // 1. Унарный вызов.
    public override Task<Book> GetBook(GetBookRequest request, ServerCallContext context)
    {
        var book = _store.Find(request.Id);
        if (book is null)
        {
            throw new RpcException(
                new Status(StatusCode.NotFound, $"Книга с id={request.Id} не найдена"));
        }

        return Task.FromResult(book);
    }

    // 2. Поток сервера.
    public override async Task ListBooks(
        ListBooksRequest request,
        IServerStreamWriter<Book> responseStream,
        ServerCallContext context)
    {
        _logger.LogInformation(
            "Запрошен каталог: автор '={Author}', годы {From}..{To}",
            request.AuthorContains, request.YearFrom, request.YearTo);

        foreach (var book in _store.Snapshot())
        {
            context.CancellationToken.ThrowIfCancellationRequested();

            if (!string.IsNullOrWhiteSpace(request.AuthorContains) &&
                !book.Author.Contains(request.AuthorContains, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (request.YearFrom > 0 && book.Year < request.YearFrom)
            {
                continue;
            }

            if (request.YearTo > 0 && book.Year > request.YearTo)
            {
                continue;
            }

            await responseStream.WriteAsync(book);
            await Task.Delay(200, context.CancellationToken);
        }
    }

    // 3. Поток клиента.
    public override async Task<ImportResult> ImportBooks(
        IAsyncStreamReader<Book> requestStream,
        ServerCallContext context)
    {
        var result = new ImportResult();

        await foreach (var incoming in requestStream.ReadAllAsync(context.CancellationToken))
        {
            if (string.IsNullOrWhiteSpace(incoming.Title) ||
                string.IsNullOrWhiteSpace(incoming.Author))
            {
                result.Skipped++;
                continue;
            }

            var created = _store.Add(
                incoming.Title.Trim(),
                incoming.Author.Trim(),
                incoming.Year,
                incoming.Isbn.Trim());

            result.Added++;
            result.AddedIds.Add(created.Id);
        }

        _logger.LogInformation(
            "Импорт завершён: добавлено {Added}, пропущено {Skipped}",
            result.Added, result.Skipped);

        return result;
    }

    // 4. Двунаправленный поток.
    public override async Task SearchBooks(
        IAsyncStreamReader<SearchRequest> requestStream,
        IServerStreamWriter<SearchResponse> responseStream,
        ServerCallContext context)
    {
        await foreach (var request in requestStream.ReadAllAsync(context.CancellationToken))
        {
            var query = request.Query.Trim();
            var response = new SearchResponse { Query = query };

            if (query.Length > 0)
            {
                // Небольшая задержка имитирует «небыстрый» поиск и делает поток наглядным.
                await Task.Delay(300, context.CancellationToken);
                response.Books.AddRange(_store.Search(query));
            }

            await responseStream.WriteAsync(response);
        }
    }
    public override Task<Book> AddBook(Book request, ServerCallContext context)
    {
        if (string.IsNullOrWhiteSpace(request.Title) ||
            string.IsNullOrWhiteSpace(request.Author))
        {
            throw new RpcException(
                new Status(StatusCode.InvalidArgument, "Название и автор книги не могут быть пустыми"));
        }

        if (request.Year < 1450 || request.Year > 2100)
        {
            throw new RpcException(
                new Status(StatusCode.InvalidArgument, "Год издания должен быть в диапазоне 1450–2100"));
        }

        var isbn = request.Isbn.Trim();
        if (!string.IsNullOrEmpty(isbn) && _store.ExistsByIsbn(isbn))
        {
            throw new RpcException(
                new Status(StatusCode.AlreadyExists, $"Книга с ISBN «{isbn}» уже существует в каталоге"));
        }

        var created = _store.Add(
            request.Title.Trim(),
            request.Author.Trim(),
            request.Year,
            isbn);

        _logger.LogInformation("Добавлена книга id={Id}: «{Title}»", created.Id, created.Title);
        return Task.FromResult(created);
    }
}