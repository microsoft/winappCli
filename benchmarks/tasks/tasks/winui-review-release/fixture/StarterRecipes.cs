namespace RecipeBox;

/// <summary>The collection that ships with the app: every style, main and dish combination (2,400 recipes).</summary>
internal static class StarterRecipes
{
    private static readonly string[] Styles = { "Smoky", "Lemony", "Spiced", "Herby", "Creamy", "Crispy", "Garlicky", "Slow-cooked", "Charred", "Honey-glazed", "Peppery", "Golden" };
    private static readonly string[] Mains = { "chicken", "chickpeas", "salmon", "tofu", "lentils", "mushrooms", "beef", "cauliflower", "prawns", "halloumi", "pork", "squash", "beans", "eggs", "aubergine", "duck", "cod", "paneer", "turkey", "lamb" };
    private static readonly string[] Dishes = { "traybake", "stew", "salad", "tacos", "curry", "pasta", "rice bowl", "soup", "pie", "skewers" };
    private static readonly string[] Meals = { "Breakfast", "Lunch", "Dinner" };

    public static IEnumerable<Recipe> Create()
    {
        var n = 0;
        foreach (var style in Styles)
        {
            foreach (var main in Mains)
            {
                foreach (var dish in Dishes)
                {
                    yield return new Recipe
                    {
                        Id = $"starter-{n}",
                        Title = $"{style} {main} {dish}",
                        Author = "__CHEF__",
                        Meal = Meals[n % Meals.Length],
                        Ingredients = new List<string> { main, "olive oil", "salt", "black pepper", dish == "pasta" ? "spaghetti" : "onion" },
                    };
                    n++;
                }
            }
        }
    }
}
