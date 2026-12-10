using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using DataHandling;
using Microsoft.Data.Sqlite;

namespace FridgeProject
{
    public partial class MainWindow : Window
    {
        private readonly ObservableCollection<PantryIngredient> _pantryIngredients = new();
        private readonly ObservableCollection<IngredientOption> _ingredientOptions = new();

        public MainWindow()
        {
            InitializeComponent();
            PantryIngredientBox.ItemsSource = _ingredientOptions;
            PantryData.ItemsSource = _pantryIngredients;
            PantryRecommendationItems.ItemsSource = _pantryIngredients;
            LoadIngredientOptions();
            LoadPantryItems();
        }

        private void LoadIngredientOptions()
        {
            try
            {
                _ingredientOptions.Clear();
                foreach (var ingredient in ReadFromDB.ReadIngredientOptions())
                {
                    _ingredientOptions.Add(ingredient);
                }
            }
            catch (SqliteException exception)
            {
                MessageBox.Show(
                    $"Could not load ingredient choices from the database: {exception.Message}",
                    "Database error",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        private void LoadPantryItems()
        {
            try
            {
                foreach (var item in ReadFromDB.ReadPantryItems())
                {
                    _pantryIngredients.Add(new PantryIngredient(item.Id, item.Ingredient, item.Amount, item.Price));
                }
            }
            catch (SqliteException exception)
            {
                MessageBox.Show(
                    $"Could not load cupboard ingredients from the database: {exception.Message}",
                    "Database error",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        private void AddIngredientToPantry_Click(object sender, RoutedEventArgs e)
        {
            var ingredientName = PantryIngredientBox.Text.Trim();
            var amount = AmountBox.Text.Trim();
            var priceText = PriceBox.Text.Trim();

            if (string.IsNullOrWhiteSpace(ingredientName) || string.IsNullOrWhiteSpace(amount))
            {
                MessageBox.Show("Enter an ingredient and amount before adding it to your cupboard.", "Missing information", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (!decimal.TryParse(priceText, NumberStyles.Currency, CultureInfo.CurrentCulture, out var price) || price < 0)
            {
                MessageBox.Show("Enter a valid, non-negative price.", "Invalid price", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            try
            {
                var pantryItem = AddToDB.AddIngredientToPantry(ingredientName, amount, price);
                _pantryIngredients.Add(new PantryIngredient(pantryItem.Id, pantryItem.Ingredient, pantryItem.Amount, pantryItem.Price));
                LoadIngredientOptions();
            }
            catch (SqliteException exception)
            {
                MessageBox.Show(
                    $"Could not add the ingredient to the database: {exception.Message}",
                    "Database error",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
                return;
            }

            PantryIngredientBox.SelectedItem = null;
            PantryIngredientBox.Text = string.Empty;
            AmountBox.Clear();
            PriceBox.Clear();
            PantryIngredientBox.Focus();
        }

        private void PantryInput_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == System.Windows.Input.Key.Enter)
            {
                e.Handled = true;
                AddIngredientToPantry_Click(sender, new RoutedEventArgs());
            }
        }

        private void DeleteSelectedIngredient_Click(object sender, RoutedEventArgs e)
        {
            if (PantryData.SelectedItem is not PantryIngredient selectedIngredient)
            {
                MessageBox.Show("Select a cupboard row to delete first.", "No row selected", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var confirmation = MessageBox.Show(
                $"Delete {selectedIngredient.Ingredient} ({selectedIngredient.Amount}) from your cupboard?",
                "Confirm deletion",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);
            if (confirmation != MessageBoxResult.Yes)
                return;

            try
            {
                if (DeleteFromDB.DeleteIngredientFromPantry(selectedIngredient.Id))
                {
                    _pantryIngredients.Remove(selectedIngredient);
                }
                else
                {
                    MessageBox.Show("That cupboard row was not found in the database.", "Delete failed", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
            catch (SqliteException exception)
            {
                MessageBox.Show(
                    $"Could not delete the ingredient from the database: {exception.Message}",
                    "Database error",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        private void RecipeSearchModeBox_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            if (PantryRecommendationPanel is not null)
            {
                PantryRecommendationPanel.Visibility = RecipeSearchModeBox.SelectedIndex == 1
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }
        }

        private void SearchRecipes_Click(object sender, RoutedEventArgs e)
        {
            var searchText = RecipeSearchTextBox.Text.Trim();
            var searchByIngredient = RecipeSearchModeBox.SelectedIndex == 1;
            var selectedLanguage = RecipeLanguageBox.SelectedValue as string;
            var language = string.IsNullOrEmpty(selectedLanguage) ? null : selectedLanguage;
            if (!searchByIngredient && string.IsNullOrWhiteSpace(searchText))
            {
                RecipeSearchStatus.Text = "Enter a recipe name to search.";
                RecipeSearchStatus.Visibility = Visibility.Visible;
                RecipeSearchResults.Visibility = Visibility.Collapsed;
                return;
            }

            try
            {
                var preferredIngredients = _pantryIngredients
                    .Where(ingredient => ingredient.IsSelected)
                    .Select(ingredient => ingredient.Ingredient)
                    .ToArray();
                var availableIngredients = _pantryIngredients
                    .Select(ingredient => ingredient.Ingredient)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
                var recipes = ReadFromDB.SearchRecipes(
                    searchText,
                    searchByIngredient,
                    preferredIngredients,
                    availableIngredients,
                    language);

                RecipeSearchResults.ItemsSource = recipes;
                RecipeSearchResults.Visibility = recipes.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
                RecipeSearchStatus.Text = recipes.Count == 0
                    ? "No matching recipes found."
                    : searchByIngredient && string.IsNullOrWhiteSpace(searchText)
                        ? $"Recommended {recipes.Count} recipe(s), prioritizing your cupboard ingredients."
                        : $"Found {recipes.Count} recipe(s). Choose one to view it.";
                RecipeSearchStatus.Visibility = Visibility.Visible;

                if (recipes.Count > 0)
                {
                    RecipeSearchResults.SelectedIndex = 0;
                }
                else
                {
                    ClearRecipeDetails();
                }
            }
            catch (SqliteException exception)
            {
                MessageBox.Show(
                    $"Could not search recipes in the database: {exception.Message}",
                    "Database error",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
            catch (JsonException exception)
            {
                MessageBox.Show(
                    $"A recipe has invalid ingredient data: {exception.Message}",
                    "Recipe data error",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        private void RecipeSearchResults_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            if (RecipeSearchResults.SelectedItem is Recipe recipe)
            {
                DisplayRecipe(recipe);
            }
        }

        private void DisplayRecipe(Recipe recipe)
        {
            RecipeName.Text = recipe.Name;
            RecipeCost.Text = recipe.CostSummary;
            RecipeIngredients.ItemsSource =
                (JsonSerializer.Deserialize<string[]>(recipe.Ingredients) ?? Array.Empty<string>())
                .Select(ingredient => new RecipeIngredientUsage(ingredient))
                .ToArray();
            UsedIngredientsStatus.Text = string.Empty;
            RecipeInstructions.Text = recipe.Instructions;
            RecipeUrl.Inlines.Clear();
            if (Uri.TryCreate(recipe.Url, UriKind.Absolute, out var recipeUri)
                && (recipeUri.Scheme == Uri.UriSchemeHttp || recipeUri.Scheme == Uri.UriSchemeHttps))
            {
                var recipeLink = new System.Windows.Documents.Hyperlink(new System.Windows.Documents.Run(recipe.Url))
                {
                    NavigateUri = recipeUri
                };
                recipeLink.RequestNavigate += RecipeUrlLink_RequestNavigate;
                RecipeUrl.Inlines.Add(recipeLink);
            }
            else
            {
                RecipeUrl.Inlines.Add(new System.Windows.Documents.Run(recipe.Url));
            }
        }

        private void RecipeUrlLink_RequestNavigate(object sender, System.Windows.Navigation.RequestNavigateEventArgs e)
        {
            try
            {
                Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
                e.Handled = true;
            }
            catch (Win32Exception exception)
            {
                MessageBox.Show(
                    $"Could not open the recipe link: {exception.Message}",
                    "Could not open link",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
                e.Handled = true;
            }
        }

        private void RemoveUsedIngredients_Click(object sender, RoutedEventArgs e)
        {
            if (RecipeIngredients.ItemsSource is not IEnumerable<RecipeIngredientUsage> recipeIngredients)
                return;

            var usedIngredients = recipeIngredients.Where(ingredient => ingredient.IsUsed).ToArray();
            if (usedIngredients.Length == 0)
            {
                UsedIngredientsStatus.Text = "Check the ingredients you used first.";
                return;
            }

            var matchedPantryItems = new HashSet<PantryIngredient>();
            var unmatchedCount = 0;
            var ambiguousCount = 0;

            foreach (var usedIngredient in usedIngredients)
            {
                var matches = _pantryIngredients
                    .Where(pantryIngredient => PantryIngredientNameMatches(usedIngredient.Description, pantryIngredient.Ingredient))
                    .ToArray();

                if (matches.Length == 1)
                    matchedPantryItems.Add(matches[0]);
                else if (matches.Length == 0)
                    unmatchedCount++;
                else
                    ambiguousCount++;
            }

            if (matchedPantryItems.Count == 0)
            {
                UsedIngredientsStatus.Text = ambiguousCount > 0
                    ? "No cupboard rows were changed because the checked recipe ingredients match multiple rows. Remove or rename duplicate cupboard entries to resolve the ambiguity."
                    : "None of the checked ingredients matched an item in your cupboard.";
                return;
            }

            var pantryItemsToRemove = matchedPantryItems.ToArray();
            var itemList = string.Join(Environment.NewLine, pantryItemsToRemove.Select(item => $"• {item.Ingredient} ({item.Amount})"));
            var confirmation = MessageBox.Show(
                $"Remove these complete cupboard entries? This does not subtract recipe quantities from their stored amounts.{Environment.NewLine}{Environment.NewLine}{itemList}",
                "Confirm used ingredients",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);
            if (confirmation != MessageBoxResult.Yes)
                return;

            try
            {
                var deletedIds = DeleteFromDB.DeleteIngredientsFromPantry(
                    pantryItemsToRemove.Select(item => item.Id).ToArray());
                foreach (var item in pantryItemsToRemove.Where(item => deletedIds.Contains(item.Id)))
                {
                    _pantryIngredients.Remove(item);
                }

                UsedIngredientsStatus.Text = $"Removed {deletedIds.Count} cupboard item(s)."
                    + (unmatchedCount > 0 ? $" {unmatchedCount} checked ingredient(s) had no cupboard match." : string.Empty)
                    + (ambiguousCount > 0 ? $" {ambiguousCount} ambiguous ingredient(s) were skipped." : string.Empty);
            }
            catch (SqliteException exception)
            {
                MessageBox.Show(
                    $"Could not update the cupboard: {exception.Message}",
                    "Database error",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        private static bool PantryIngredientNameMatches(string recipeIngredient, string pantryIngredient)
        {
            if (string.IsNullOrWhiteSpace(pantryIngredient))
                return false;

            var pattern = $@"(?<![\p{{L}}\p{{N}}]){Regex.Escape(pantryIngredient.Trim())}(?![\p{{L}}\p{{N}}])";
            return Regex.IsMatch(recipeIngredient, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        private void ClearRecipeDetails()
        {
            RecipeName.Text = string.Empty;
            RecipeCost.Text = string.Empty;
            RecipeIngredients.ItemsSource = null;
            RecipeInstructions.Text = string.Empty;
            RecipeUrl.Text = string.Empty;
        }

        private void RandomRecipe_Click(object sender, RoutedEventArgs e)
        {
            var selectedLanguage = RecipeLanguageBox.SelectedValue as string;
            var language = string.IsNullOrEmpty(selectedLanguage) ? null : selectedLanguage;
            var recipe = ReadFromDB.ReadRandomFromDB(language);

            if (recipe is null)
            {
                RecipeName.Text = "No recipes found.";
                RecipeCost.Text = string.Empty;
                RecipeIngredients.ItemsSource = null;
                RecipeInstructions.Text = string.Empty;
                RecipeUrl.Text = string.Empty;
                return;
            }

            DisplayRecipe(recipe);
            RecipeSearchResults.SelectedItem = null;
        }

        private sealed class RecipeIngredientUsage(string description)
        {
            public string Description { get; } = description;
            public bool IsUsed { get; set; }
        }

        private sealed class PantryIngredient(long id, string ingredient, string amount, decimal price)
        {
            public long Id { get; } = id;
            public string Ingredient { get; } = ingredient;
            public string Amount { get; set; } = amount;
            public decimal Price { get; set; } = price;
            public bool IsSelected { get; set; }
        }
    }
}