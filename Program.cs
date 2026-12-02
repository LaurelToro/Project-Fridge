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
        var databaseExists = File.Exists(DbPath);
        if (!databaseExists && (args.Length == 0 || !Directory.Exists(args[0])))
        {
            Console.WriteLine("Usage: ProjectFridge <path to recipes folder>");
            return;
        }

        CreateDatabase();
        if (!databaseExists)
        {
            InsertToDB(args[0]);
        }
        Console.WriteLine("Database ready. Add ingredients to the database and pantry.");
        Console.WriteLine("Add ingredients to the pantry by pressing 1, or press 2 to add to the database: ");
        var choice = Console.ReadLine();
        if (choice == "1")
            AddIngredientPantry();
        else if (choice == "2")
            AddIngredient();
            ListIngredients();
        if (choice != "1" && choice != "2")
            Console.WriteLine("Invalid choice. Exiting.");
    }

    static void InsertToDB(string recipesFolder)
    {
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
            INSERT OR IGNORE INTO Recipes (SourceKey, Title, Ingredients, Instructions, Url)
            VALUES ($key, $title, $ingredients, $instructions, $url);
            """;
        var pKey = command.Parameters.Add("$key", SqliteType.Text);
        var pTitle = command.Parameters.Add("$title", SqliteType.Text);
        var pIngredients = command.Parameters.Add("$ingredients", SqliteType.Text);
        var pInstructions = command.Parameters.Add("$instructions", SqliteType.Text);
        var pUrl = command.Parameters.Add("$url", SqliteType.Text);

        int imported = 0, failed = 0;

        foreach (var file in Directory.EnumerateFiles(recipesFolder, "*.json", SearchOption.AllDirectories))
        {
            try
            {
                using var stream = File.OpenRead(file);
                using var doc = JsonDocument.Parse(stream);
                var root = doc.RootElement;

                var title = root.GetProperty("title").GetString() ?? "";
                var ingredients = root.GetProperty("ingredients").EnumerateArray()
                    .Select(e => e.GetString() ?? "").ToList();
                var directions = root.GetProperty("directions").EnumerateArray()
                    .Select(e => e.GetString() ?? "").ToList();
                var url = root.TryGetProperty("url", out var u) ? u.GetString() : null;

                pKey.Value = Path.GetRelativePath(recipesFolder, file);
                pTitle.Value = title;
                pIngredients.Value = JsonSerializer.Serialize(ingredients);
                pInstructions.Value = string.Join("\n", directions);
                pUrl.Value = (object?)url ?? DBNull.Value;

                command.ExecuteNonQuery();
                imported++;

                if (imported % 5000 == 0)
                    Console.WriteLine($"{imported} imported...");
            }
            catch (Exception ex)
            {
                failed++;
                Console.WriteLine($"Skipped {file}: {ex.Message}");
            }
        }
        transaction.Commit();
        Console.WriteLine($"Done. Imported: {imported}, failed: {failed}");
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
                Title        TEXT NOT NULL,
                Ingredients  TEXT NOT NULL,
                Instructions TEXT NOT NULL,
                Url          TEXT
            );

            CREATE TABLE IF NOT EXISTS Ingredients (
                Id          INTEGER PRIMARY KEY,
                Ingredient  TEXT NOT NULL,
                Price       REAL NOT NULL
            );

            CREATE TABLE IF NOT EXISTS AvailableIngredients (
                Id          INTEGER PRIMARY KEY,
                Ingredient  TEXT NOT NULL UNIQUE,
                Amount      REAL NOT NULL
            );
            """;

        command.ExecuteNonQuery();
        Console.WriteLine($"Database ready: {DbPath}");
    }

    static void AddIngredientPantry()
    {
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DbPath,
            ForeignKeys = true
        }.ToString();
        var IngredientName = "";
        var Amount = 0.0;
        Console.WriteLine("Add ingredient to pantry: ");
        IngredientName=Console.ReadLine();
        Console.WriteLine("Enter amount: ");
        Amount = Convert.ToDouble(Console.ReadLine());

        using var connection = new SqliteConnection(connectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT OR REPLACE INTO AvailableIngredients (Ingredient, Amount)
            VALUES ($ingredient, $amount);
            """;
        command.Parameters.AddWithValue("$ingredient", IngredientName);
        command.Parameters.AddWithValue("$amount", Amount);
        command.ExecuteNonQuery();
    }
    static void AddIngredient()
    {
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DbPath,
            ForeignKeys = true
        }.ToString();
        var IngredientName = "";
        var Price = 0.0m;
        Console.WriteLine("Add ingredient to database: ");
        IngredientName=Console.ReadLine();
        Console.WriteLine("Enter price: ");
        Price = Convert.ToDecimal(Console.ReadLine());

        using var connection = new SqliteConnection(connectionString);
        connection.Open();

        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT OR REPLACE INTO Ingredients (Ingredient, Price)
            VALUES ($ingredient, $price);
            """;
        command.Parameters.AddWithValue("$ingredient", IngredientName);
        command.Parameters.AddWithValue("$price", Price);

        command.ExecuteNonQuery();
    }
    static void ListIngredients()
    {
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DbPath,
            ForeignKeys = true
        }.ToString();

        using var connection = new SqliteConnection(connectionString);
        connection.Open();

        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Ingredient, Price FROM Ingredients;";

        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var ingredient = reader.GetString(0);
            var price = reader.GetDecimal(1);
            Console.WriteLine($"Ingredient: {ingredient}, Price: {price}");
        }
    }
}