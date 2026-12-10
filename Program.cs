using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;

class Program
{
    static string DbFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ProjectFridge");
    static string DbPath => Path.Combine(DbFolder, "recipes.db");

    static void Main(string[] args)
    {
        if ((args.Length != 2 && args.Length != 4) ||
            args[0] != "--import-json" ||
            !File.Exists(args[1]) ||
            (args.Length == 4 && args[2] != "--language"))
        {
            Console.WriteLine("Usage: ProjectFridge --import-json <path to recipes.json> [--language <language tag>]");
            return;
        }

        var language = args.Length == 4 ? NormalizeLanguage(args[3]) : "en";
        CreateDatabase();
        ImportJsonFile(args[1], language);
    }

    static string NormalizeLanguage(string language)
    {
        if (string.IsNullOrWhiteSpace(language))
            throw new ArgumentException("A language tag is required.", nameof(language));

        try
        {
            return CultureInfo.GetCultureInfo(language).Name;
        }
        catch (CultureNotFoundException exception)
        {
            throw new ArgumentException($"'{language}' is not a valid language tag.", nameof(language), exception);
        }
    }

    static void ImportJsonFile(string jsonPath, string language)
    {
        using var stream = File.OpenRead(jsonPath);
        using var document = JsonDocument.Parse(stream);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
            throw new JsonException("The recipes JSON file must contain an array.");

        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DbPath,
            ForeignKeys = true
        }.ToString();

        using var connection = new SqliteConnection(connectionString);
        connection.Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO Recipes (SourceKey, Language, Title, Ingredients, Instructions, Url, Description, Author)
            VALUES ($key, $language, $title, $ingredients, $instructions, $url, $description, $author)
            ON CONFLICT(SourceKey) DO UPDATE SET
                Language = excluded.Language,
                Title = excluded.Title,
                Ingredients = excluded.Ingredients,
                Instructions = excluded.Instructions,
                Url = excluded.Url,
                Description = excluded.Description,
                Author = excluded.Author;
            """;

        var pKey = command.Parameters.Add("$key", SqliteType.Text);
        var pLanguage = command.Parameters.Add("$language", SqliteType.Text);
        var pTitle = command.Parameters.Add("$title", SqliteType.Text);
        var pIngredients = command.Parameters.Add("$ingredients", SqliteType.Text);
        var pInstructions = command.Parameters.Add("$instructions", SqliteType.Text);
        var pUrl = command.Parameters.Add("$url", SqliteType.Text);
        var pDescription = command.Parameters.Add("$description", SqliteType.Text);
        var pAuthor = command.Parameters.Add("$author", SqliteType.Text);

        var imported = 0;
        foreach (var recipe in document.RootElement.EnumerateArray())
        {
            if (recipe.ValueKind != JsonValueKind.Object)
                throw new JsonException($"Recipe at index {imported} must be an object.");

            var title = GetRequiredString(recipe, imported, "Name");
            var url = GetRequiredString(recipe, imported, "url", "Url");
            var ingredients = GetRequiredStringArray(recipe, imported, "Ingredients");
            var instructions = GetRequiredStringOrArray(recipe, imported, "Method", "Instructions");

            pKey.Value = $"{Path.GetFileName(jsonPath)}:{url}";
            pLanguage.Value = language;
            pTitle.Value = title;
            pIngredients.Value = JsonSerializer.Serialize(ingredients);
            pInstructions.Value = instructions;
            pUrl.Value = url;
            pDescription.Value = (object?)GetOptionalString(recipe, "Description", imported) ?? DBNull.Value;
            pAuthor.Value = (object?)GetOptionalString(recipe, "Author", imported) ?? DBNull.Value;

            command.ExecuteNonQuery();
            imported++;
        }

        transaction.Commit();
        Console.WriteLine($"Done. Imported or updated: {imported}, failed: 0");
    }

    static string GetRequiredString(JsonElement recipe, int index, params string[] propertyNames)
    {
        foreach (var propertyName in propertyNames)
        {
            if (recipe.TryGetProperty(propertyName, out var value))
            {
                if (value.ValueKind != JsonValueKind.String)
                    throw new JsonException($"Recipe at index {index} must have a string '{propertyName}'.");

                return value.GetString()!;
            }
        }

        throw new JsonException(
            $"Recipe at index {index} must have a string '{string.Join("' or '", propertyNames)}'.");
    }

    static string? GetOptionalString(JsonElement recipe, string propertyName, int index)
    {
        if (!recipe.TryGetProperty(propertyName, out var value) || value.ValueKind == JsonValueKind.Null)
            return null;
        if (value.ValueKind != JsonValueKind.String)
            throw new JsonException($"Recipe at index {index} has a non-string '{propertyName}'.");

        return value.GetString();
    }

    static List<string> GetRequiredStringArray(JsonElement recipe, int index, params string[] propertyNames)
    {
        JsonElement value = default;
        string? matchedProperty = null;
        foreach (var propertyName in propertyNames)
        {
            if (recipe.TryGetProperty(propertyName, out value))
            {
                matchedProperty = propertyName;
                break;
            }
        }

        if (matchedProperty is null || value.ValueKind != JsonValueKind.Array)
            throw new JsonException(
                $"Recipe at index {index} must have an array '{string.Join("' or '", propertyNames)}'.");

        var items = new List<string>();
        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
                throw new JsonException($"Recipe at index {index} has a non-string item in '{matchedProperty}'.");
            items.Add(item.GetString()!);
        }

        return items;
    }

    static string GetRequiredStringOrArray(JsonElement recipe, int index, params string[] propertyNames)
    {
        JsonElement value = default;
        string? matchedProperty = null;
        foreach (var propertyName in propertyNames)
        {
            if (recipe.TryGetProperty(propertyName, out value))
            {
                matchedProperty = propertyName;
                break;
            }
        }

        if (matchedProperty is null)
            throw new JsonException(
                $"Recipe at index {index} must have a string or string array '{string.Join("' or '", propertyNames)}'.");

        if (value.ValueKind == JsonValueKind.String)
            return value.GetString()!;

        if (value.ValueKind != JsonValueKind.Array)
            throw new JsonException(
                $"Recipe at index {index} must have a string or string array '{matchedProperty}'.");

        var steps = new List<string>();
        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
                throw new JsonException(
                    $"Recipe at index {index} has a non-string item in '{matchedProperty}'.");
            steps.Add(item.GetString()!);
        }

        return string.Join("\n", steps);
    }

    static void CreateDatabase()
    {
        Directory.CreateDirectory(DbFolder);

        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DbPath,
            ForeignKeys = true
        }.ToString();

        using var connection = new SqliteConnection(connectionString);
        connection.Open();

        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS Recipes (
                Id           INTEGER PRIMARY KEY,
                SourceKey    TEXT NOT NULL UNIQUE,
                Language     TEXT NOT NULL DEFAULT 'en',
                Title        TEXT NOT NULL,
                Ingredients  TEXT NOT NULL,
                Instructions TEXT NOT NULL,
                Url          TEXT,
                Description  TEXT,
                Author       TEXT
            );

            CREATE TABLE IF NOT EXISTS AvailableIngredients (
                Id         INTEGER PRIMARY KEY,
                Ingredient TEXT NOT NULL,
                Amount     REAL NOT NULL
            );

            CREATE TABLE IF NOT EXISTS Ingredients (
                Id         INTEGER PRIMARY KEY,
                Ingredient TEXT NOT NULL,
                Price      REAL NOT NULL
            );
            """;

        command.ExecuteNonQuery();
        EnsureRecipeColumn(connection, "Description");
        EnsureRecipeColumn(connection, "Author");
        EnsureRecipeColumn(connection, "Language", "TEXT NOT NULL DEFAULT 'en'");
    }

    static void EnsureRecipeColumn(SqliteConnection connection, string columnName, string columnDefinition = "TEXT")
    {
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA table_info(Recipes);";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (reader.GetString(1) == columnName)
                return;
        }

        reader.Close();
        using var alterCommand = connection.CreateCommand();
        alterCommand.CommandText = $"ALTER TABLE Recipes ADD COLUMN {columnName} {columnDefinition};";
        alterCommand.ExecuteNonQuery();
    }
}