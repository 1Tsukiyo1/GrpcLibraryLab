using GrpcLibrary.Protos;

namespace GrpcLibrary.Server.Services;

public class LibraryStore
{
    private readonly object _sync = new();
    private readonly List<Book> _books = new();
    private int _nextId = 1;

    public LibraryStore()
    {
        Add("Мастер и Маргарита", "М. А. Булгаков", 1967, "978-5-00000-001-1");
        Add("Преступление и наказание", "Ф. М. Достоевский", 1866, "978-5-00000-002-8");
        Add("Война и мир", "Л. Н. Толстой", 1869, "978-5-00000-003-5");
        Add("Евгений Онегин", "А. С. Пушкин", 1833, "978-5-00000-004-2");
        Add("Тихий Дон", "М. А. Шолохов", 1940, "978-5-00000-005-9");
    }

    public Book? Find(int id)
    {
        lock (_sync)
        {
            return _books.FirstOrDefault(b => b.Id == id)?.Clone();
        }
    }

    public bool ExistsByIsbn(string isbn)
    {
        if (string.IsNullOrWhiteSpace(isbn))
        {
            return false;
        }

        lock (_sync)
        {
            return _books.Any(b =>
                !string.IsNullOrWhiteSpace(b.Isbn) &&
                string.Equals(b.Isbn.Trim(), isbn.Trim(), StringComparison.OrdinalIgnoreCase));
        }
    }

    public List<Book> Snapshot()
    {
        lock (_sync)
        {
            return _books.Select(b => b.Clone()).ToList();
        }
    }

    public List<Book> Search(string query)
    {
        lock (_sync)
        {
            return _books
                .Where(b =>
                    b.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    b.Author.Contains(query, StringComparison.OrdinalIgnoreCase))
                .Select(b => b.Clone())
                .ToList();
        }
    }

    public Book Add(string title, string author, int year, string isbn)
    {
        lock (_sync)
        {
            var book = new Book
            {
                Id = _nextId++,
                Title = title,
                Author = author,
                Year = year,
                Isbn = isbn
            };
            _books.Add(book);
            return book.Clone();
        }
    }
}