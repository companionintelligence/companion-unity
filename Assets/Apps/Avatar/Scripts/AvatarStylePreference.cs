using System;
using Companion.AI;
using UnityEngine;

namespace Companion.Avatar
{
    /// <summary>
    /// The avatar the user chose in Settings (<see cref="AvatarStyles"/>), kept in PlayerPrefs. <see cref="AvatarApp"/>
    /// shows it, and follows <see cref="Changed"/>.
    /// </summary>
    public static class AvatarStylePreference
    {
        /// <summary>Raised when the choice changes.</summary>
        public static event Action<AvatarStyle> Changed;

        public static AvatarStyle Current
        {
            get => AvatarStyles.Parse(PlayerPrefs.GetString(AvatarStyles.PreferenceKey, AvatarStyles.ModelValue));
            set
            {
                if (value == Current) return;
                PlayerPrefs.SetString(AvatarStyles.PreferenceKey, AvatarStyles.Store(value));
                PlayerPrefs.Save();
                Changed?.Invoke(value);
            }
        }
    }
}
