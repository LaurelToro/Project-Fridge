using Microsoft.Data.Sqlite;

class Program
{
    static void Main(string[] args)
    {
        var folder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ProjectFridge");

        Directory.CreateDirectory(folder);

        var databasePath = Path.Combine(folder, "recipes.db");
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            ForeignKeys = true
        }.ToString();

        using var connection = new SqliteConnection(connectionString);
        connection.Open();

        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS Recipes (
                Id        INTEGER PRIMARY KEY,
                SourceKey TEXT NOT NULL UNIQUE,
                Title     TEXT NOT NULL,
                Source    TEXT,
                Url       TEXT,
                Language  TEXT
            );

            CREATE TABLE IF NOT EXISTS Ingredients (
                RecipeId INTEGER NOT NULL REFERENCES Recipes(Id) ON DELETE CASCADE,
                Position INTEGER NOT NULL,
                Text     TEXT NOT NULL,
                PRIMARY KEY (RecipeId, Position)
            );

            CREATE TABLE IF NOT EXISTS Directions (
                RecipeId INTEGER NOT NULL REFERENCES Recipes(Id) ON DELETE CASCADE,
                Position INTEGER NOT NULL,
                Text     TEXT NOT NULL,
                PRIMARY KEY (RecipeId, Position)
            );
            """;

        command.ExecuteNonQuery();

        Console.WriteLine($"Database ready: {databasePath}");
    }
}