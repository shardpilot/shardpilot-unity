using System.Collections;
using UnityEngine;

namespace ShardPilot.Samples
{
    public sealed class ShardPilotMoreGamesSample : MonoBehaviour
    {
        [SerializeField] private string store = "google_play";
        [SerializeField] private string placement = "more_games";
        private readonly ShardPilotPromotionOptions _options = new ShardPilotPromotionOptions();
        private Coroutine _opening;

        public void SetAudience(bool presentationAllowed, bool child, int? minimumAge, string language)
        {
            _options.PresentationAllowed = presentationAllowed;
            _options.Child = child;
            _options.Age = minimumAge;
            _options.Language = language;
        }

        public void OpenMoreGames()
        {
            if (!_options.PresentationAllowed || _opening != null || ShardPilotSdk.ShowMoreGamesShelf(store, placement, _options)) return;
            if (ShardPilotSdk.RefreshPromotions(store, new[] { placement })) _opening = StartCoroutine(OpenWhenReady());
        }

        private IEnumerator OpenWhenReady()
        {
            var deadline = Time.realtimeSinceStartup + 15f;
            var interval = new WaitForSecondsRealtime(0.2f);
            do
            {
                yield return interval;
                if (!isActiveAndEnabled || !_options.PresentationAllowed ||
                    ShardPilotSdk.ShowMoreGamesShelf(store, placement, _options)) break;
            }
            while (Time.realtimeSinceStartup < deadline);
            _opening = null;
        }

        private void OnGUI()
        {
            if (_options.PresentationAllowed && GUI.Button(new Rect(16, 16, 132, 38), "More Games")) OpenMoreGames();
        }

        private void OnDisable()
        {
            if (_opening != null) StopCoroutine(_opening);
            _opening = null;
        }
    }
}
