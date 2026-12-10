using System;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
/*
 DB Table Structure:
///////////////////
Recipes:
ID, SourceKey, Title, Ingredients, Instructions, URL, Description, Author, Language
///////////////////
Ingredients:
ID, Ingredient, Price
///////////////////
AvailableIngredients (AKA, Pantry):
ID, Ingredient, Amount
*/


namespace DataHandling
{
    internal static class DatabaseStorage
    {
        private const string SeedDatabaseResource = "FridgeProject.recipes.db";
        private static readonly string DbFolder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ProjectFridge");

        public static string DatabasePath => Path.Combine(DbFolder, "recipes.db");

        public static void EnsureInitialized()
        {
            Directory.CreateDirectory(DbFolder);
            if (File.Exists(DatabasePath))
                return;

            using var seedDatabase = typeof(DatabaseStorage).Assembly.GetManifestResourceStream(SeedDatabaseResource)
                ?? throw new FileNotFoundException("The bundled recipe database could not be found.");
            var temporaryPath = DatabasePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var temporaryFile = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    seedDatabase.CopyTo(temporaryFile);
                }

                try
                {
                    File.Move(temporaryPath, DatabasePath);
                }
                catch (IOException) when (File.Exists(DatabasePath))
                {
                }
            }
            finally
            {
                if (File.Exists(temporaryPath))
                    File.Delete(temporaryPath);
            }
        }
    }

    public sealed record Recipe(string Name, string Ingredients, string Instructions, string Url)
    {
        public decimal EstimatedCost { get; init; }
        public int PricedIngredientCount { get; init; }
        public int IngredientCount { get; init; }
        public string CostSummary => PricedIngredientCount == 0
            ? "No listed ingredient prices available"
            : $"Estimated ingredient cost: {EstimatedCost:C2} ({PricedIngredientCount} of {IngredientCount} ingredients priced)";
    }

    public sealed record PantryItem(long Id, string Ingredient, string Amount, decimal Price);
    public sealed record IngredientOption(string Ingredient);

    public static class ReadFromDB
    {
        static string DbPath => DatabaseStorage.DatabasePath;
        private sealed record IngredientPrice(string Ingredient, decimal Price);

        private static List<IngredientPrice> ReadIngredientPrices(SqliteConnection connection)
        {
            using var command = connection.CreateCommand();
            command.CommandText = @"
                SELECT Ingredient, Price
                FROM Ingredients
                WHERE ID IN (
                    SELECT MAX(ID)
                    FROM Ingredients
                    WHERE Ingredient IS NOT NULL AND trim(Ingredient) <> ''
                    GROUP BY lower(trim(Ingredient)))
                ORDER BY length(trim(Ingredient)) DESC, Ingredient COLLATE NOCASE;";
            using var reader = command.ExecuteReader();
            var prices = new List<IngredientPrice>();
            while (reader.Read())
            {
                prices.Add(new IngredientPrice(reader.GetString(0), reader.GetDecimal(1)));
            }

            return prices;
        }

        private static Recipe WithEstimatedCost(Recipe recipe, IReadOnlyList<IngredientPrice> prices)
        {
            var ingredients = JsonSerializer.Deserialize<string[]>(recipe.Ingredients) ?? Array.Empty<string>();
            var estimatedCost = 0m;
            var pricedIngredientCount = 0;
            foreach (var ingredient in ingredients)
            {
                if (string.IsNullOrWhiteSpace(ingredient))
                    continue;

                var price = prices.FirstOrDefault(candidate => Regex.IsMatch(
                    ingredient,
                    $@"(?<![\p{{L}}\p{{N}}]){Regex.Escape(candidate.Ingredient.Trim())}(?:s)?(?![\p{{L}}\p{{N}}])",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));
                if (price is null)
                    continue;

                estimatedCost += price.Price;
                pricedIngredientCount++;
            }

            return recipe with
            {
                EstimatedCost = estimatedCost,
                PricedIngredientCount = pricedIngredientCount,
                IngredientCount = ingredients.Length
            };
        }

        public static List<PantryItem> ReadPantryItems()
        {
            using var connection = new SqliteConnection($"Data Source={DbPath}");
            connection.Open();

            using var command = connection.CreateCommand();
            command.CommandText = @"
                SELECT available.ID, available.Ingredient, available.Amount, COALESCE(ingredients.Price, 0)
                FROM AvailableIngredients AS available
                LEFT JOIN (
                    SELECT lower(trim(Ingredient)) AS IngredientKey, MAX(Price) AS Price
                    FROM Ingredients
                    GROUP BY lower(trim(Ingredient))
                ) AS ingredients
                    ON ingredients.IngredientKey = lower(trim(available.Ingredient))
                ORDER BY available.Ingredient;";

            using var reader = command.ExecuteReader();
            var pantryItems = new List<PantryItem>();
            while (reader.Read())
            {
                pantryItems.Add(new PantryItem(
                    reader.GetInt64(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.GetDecimal(3)));
            }

            return pantryItems;
        }

        public static List<IngredientOption> ReadIngredientOptions()
        {
            using var connection = new SqliteConnection($"Data Source={DbPath}");
            connection.Open();

            using var command = connection.CreateCommand();
            command.CommandText = @"
                SELECT MIN(Ingredient)
                FROM Ingredients
                WHERE Ingredient IS NOT NULL AND trim(Ingredient) <> ''
                GROUP BY lower(trim(Ingredient))
                ORDER BY MIN(Ingredient) COLLATE NOCASE;";

            using var reader = command.ExecuteReader();
            var ingredients = new List<IngredientOption>();
            while (reader.Read())
            {
                ingredients.Add(new IngredientOption(reader.GetString(0)));
            }

            return ingredients;
        }

        public static Recipe? ReadRandomFromDB(string? language = null)
        {
            using var connection = new SqliteConnection($"Data Source={DbPath}");
            connection.Open();
            var command = connection.CreateCommand();
            command.CommandText = "SELECT Title, Ingredients, Instructions, URL FROM Recipes WHERE (@language IS NULL OR Language = @language) ORDER BY RANDOM() LIMIT 1;";
            command.Parameters.AddWithValue("@language", (object?)language ?? DBNull.Value);
            Recipe recipe;
            using (var reader = command.ExecuteReader())
            {
                if (!reader.Read())
                    return null;

                recipe = new Recipe(
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.GetString(3));
            }

            return WithEstimatedCost(recipe, ReadIngredientPrices(connection));
        }

        public static List<Recipe> SearchRecipes(
            string searchText,
            bool searchByIngredient,
            IReadOnlyCollection<string> preferredIngredients,
            IReadOnlyCollection<string> availableIngredients,
            string? language = null)
        {
            using var connection = new SqliteConnection($"Data Source={DbPath}");
            connection.Open();

            var ingredientPrices = ReadIngredientPrices(connection);
            using var command = connection.CreateCommand();
            if (!searchByIngredient)
            {
                command.CommandText = "SELECT Title, Ingredients, Instructions, URL FROM Recipes WHERE (@language IS NULL OR Language = @language) AND Title LIKE @searchText COLLATE NOCASE ORDER BY Title LIMIT 50;";
                command.Parameters.AddWithValue("@language", (object?)language ?? DBNull.Value);
                command.Parameters.AddWithValue("@searchText", $"%{searchText}%");

                using var titleReader = command.ExecuteReader();
                var titleMatches = new List<Recipe>();
                while (titleReader.Read())
                {
                    titleMatches.Add(WithEstimatedCost(new Recipe(
                        titleReader.GetString(0),
                        titleReader.GetString(1),
                        titleReader.GetString(2),
                        titleReader.GetString(3)), ingredientPrices));
                }

                return titleMatches;
            }

            command.CommandText = "SELECT Title, Ingredients, Instructions, URL FROM Recipes WHERE (@language IS NULL OR Language = @language);";
            command.Parameters.AddWithValue("@language", (object?)language ?? DBNull.Value);
            using var reader = command.ExecuteReader();
            var selectedIngredients = preferredIngredients
                .Where(ingredient => !string.IsNullOrWhiteSpace(ingredient))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            var rankedRecipes = new List<(Recipe Recipe, int PreferredMatches, int AvailableMatches)>();
            while (reader.Read())
            {
                var recipe = new Recipe(
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.GetString(3));
                var recipeIngredients = System.Text.Json.JsonSerializer.Deserialize<string[]>(recipe.Ingredients)
                    ?? Array.Empty<string>();

                if (!string.IsNullOrWhiteSpace(searchText)
                    && !recipeIngredients.Any(ingredient => ingredient.Contains(searchText, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                var preferredMatches = selectedIngredients.Count(preferredIngredient =>
                    recipeIngredients.Any(ingredient => ingredient.Contains(preferredIngredient, StringComparison.OrdinalIgnoreCase)));
                if (preferredMatches < selectedIngredients.Length)
                {
                    continue;
                }

                var availableMatches = availableIngredients.Count(availableIngredient =>
                    recipeIngredients.Any(ingredient => ingredient.Contains(availableIngredient, StringComparison.OrdinalIgnoreCase)));

                rankedRecipes.Add((recipe, preferredMatches, availableMatches));
            }

            return rankedRecipes
                .OrderByDescending(result => result.PreferredMatches)
                .ThenByDescending(result => result.AvailableMatches)
                .ThenBy(result => result.Recipe.Name, StringComparer.OrdinalIgnoreCase)
                .Take(50)
                .Select(result => WithEstimatedCost(result.Recipe, ingredientPrices))
                .ToList();
        }
    }
    public static class AddToDB
    {
        static string DbPath => DatabaseStorage.DatabasePath;

        public static PantryItem AddIngredientToPantry(string ingredient, string amount, decimal price)
        {
            using var connection = new SqliteConnection($"Data Source={DbPath}");
            connection.Open();
            using var transaction = connection.BeginTransaction();

            string canonicalIngredient;
            using (var findIngredientCommand = connection.CreateCommand())
            {
                findIngredientCommand.Transaction = transaction;
                findIngredientCommand.CommandText = "SELECT Ingredient FROM Ingredients WHERE lower(trim(Ingredient)) = lower(trim(@ingredient)) ORDER BY ID LIMIT 1;";
                findIngredientCommand.Parameters.AddWithValue("@ingredient", ingredient);
                canonicalIngredient = findIngredientCommand.ExecuteScalar() as string ?? ingredient;
            }

            using (var updatePriceCommand = connection.CreateCommand())
            {
                updatePriceCommand.Transaction = transaction;
                updatePriceCommand.CommandText = "UPDATE Ingredients SET Ingredient = @canonicalIngredient, Price = @price WHERE lower(trim(Ingredient)) = lower(trim(@ingredient));";
                updatePriceCommand.Parameters.AddWithValue("@canonicalIngredient", canonicalIngredient);
                updatePriceCommand.Parameters.AddWithValue("@ingredient", ingredient);
                updatePriceCommand.Parameters.AddWithValue("@price", price);
                if (updatePriceCommand.ExecuteNonQuery() == 0)
                {
                    using var insertIngredientCommand = connection.CreateCommand();
                    insertIngredientCommand.Transaction = transaction;
                    insertIngredientCommand.CommandText = "INSERT INTO Ingredients (Ingredient, Price) VALUES (@ingredient, @price);";
                    insertIngredientCommand.Parameters.AddWithValue("@ingredient", canonicalIngredient);
                    insertIngredientCommand.Parameters.AddWithValue("@price", price);
                    insertIngredientCommand.ExecuteNonQuery();
                }
            }

            using var pantryCommand = connection.CreateCommand();
            pantryCommand.Transaction = transaction;
            pantryCommand.CommandText = "INSERT INTO AvailableIngredients (Ingredient, Amount) VALUES (@ingredient, @amount) RETURNING ID;";
            pantryCommand.Parameters.AddWithValue("@ingredient", canonicalIngredient);
            pantryCommand.Parameters.AddWithValue("@amount", amount);
            var pantryItemId = Convert.ToInt64(pantryCommand.ExecuteScalar());

            transaction.Commit();
            return new PantryItem(pantryItemId, canonicalIngredient, amount, price);
        }
    }

    public static class DeleteFromDB
    {
        static string DbPath => DatabaseStorage.DatabasePath;

        public static List<long> DeleteIngredientsFromPantry(IReadOnlyCollection<long> pantryItemIds)
        {
            if (pantryItemIds.Count == 0)
                return new List<long>();

            using var connection = new SqliteConnection($"Data Source={DbPath}");
            connection.Open();
            using var transaction = connection.BeginTransaction();

            var deletedIds = new List<long>();
            foreach (var pantryItemId in pantryItemIds.Distinct())
            {
                using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = "DELETE FROM AvailableIngredients WHERE ID = @id;";
                command.Parameters.AddWithValue("@id", pantryItemId);
                if (command.ExecuteNonQuery() == 1)
                    deletedIds.Add(pantryItemId);
            }

            transaction.Commit();
            return deletedIds;
        }

        public static bool DeleteIngredientFromPantry(long pantryItemId)
        {
            return DeleteIngredientsFromPantry(new[] { pantryItemId }).Count == 1;
        }
    }
}
