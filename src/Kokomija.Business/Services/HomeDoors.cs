namespace Kokomija.Services
{
    /// <summary>The rule for the two doors on the home page, apart from where the choice is stored (HomeDoorsService).</summary>
    public static class HomeDoors
    {
        public const int Count = 2;

        /// <summary>
        /// A chosen category keeps its place while it is in the menu. A place with no choice, with one that left the
        /// menu, or with the same one twice goes to the first menu category not on a door yet.
        /// </summary>
        public static IReadOnlyList<T> Pick<T>(IReadOnlyList<T> menu, Func<T, int> id, int first, int second) where T : class
        {
            var places = new T?[Count];
            places[0] = menu.FirstOrDefault(c => id(c) == first);
            places[1] = first == second ? null : menu.FirstOrDefault(c => id(c) == second);
            for (var i = 0; i < places.Length; i++)
            {
                places[i] ??= menu.FirstOrDefault(c => !places.Contains(c));
            }
            return places.Where(c => c != null).Select(c => c!).ToList();
        }
    }
}
