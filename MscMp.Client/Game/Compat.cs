using UnityEngine;

namespace MscMp.Client.Game
{
    /// <summary>Адаптеры под старый Unity 5 API.</summary>
    public static class Compat
    {
        /// <summary>GetComponentInChildren с includeInactive (нет в Unity 5).</summary>
        public static T GetComponentInChildren<T>(GameObject go, bool includeInactive) where T : Component
        {
            var arr = go.GetComponentsInChildren(typeof(T), includeInactive);
            return arr.Length > 0 ? (T)(object)arr[0] : null;
        }
    }
}
