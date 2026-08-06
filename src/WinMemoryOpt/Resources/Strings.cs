using System.Globalization;
using System.Resources;

namespace WinMemoryOpt.Resources
{
    /// <summary>
    /// Provides access to the localized string resources.
    /// Satellite assemblies for zh-TW are used when CurrentUICulture is set.
    /// </summary>
    internal static class Strings
    {
        private static ResourceManager? _resourceManager;

        /// <summary>
        /// Returns the cached ResourceManager for WinMemoryOpt.Resources.Strings.
        /// </summary>
        public static ResourceManager ResourceManager
        {
            get
            {
                if (_resourceManager is null)
                {
                    _resourceManager = new ResourceManager(
                        "WinMemoryOpt.Resources.Strings",
                        typeof(Strings).Assembly);
                }
                return _resourceManager;
            }
        }

        /// <summary>
        /// Gets a localized string by key using the current UI culture.
        /// Falls back to en-US if the key is not found in the current culture.
        /// </summary>
        public static string Get(string key)
        {
            return ResourceManager.GetString(key, CultureInfo.CurrentUICulture) ?? key;
        }
    }
}
