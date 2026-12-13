// MonoGame - Copyright (C) MonoGame Foundation, Inc
// This file is subject to the terms and conditions defined in
// file 'LICENSE.txt', which is part of this source code package.

#if !TVOS
using System;

using UIKit;

namespace Microsoft.Xna.Framework
{
    partial class iOSGameView
    {
        // The interaction does not keep its delegate alive, so the view holds both.
        private UIPointerInteraction _pointerInteraction;
        private PointerStyleDelegate _pointerDelegate;

        /// <summary>
        /// Makes the system pointer over this view follow <see cref="Game.IsMouseVisible"/>, which iOS otherwise
        /// ignores: a trackpad or mouse draws its own pointer whatever the game asks. A no-op before iOS 13.4.
        /// </summary>
        private void AttachPointerInteraction()
        {
            if (_pointerInteraction != null || !OperatingSystem.IsIOSVersionAtLeast(13, 4))
                return;

            _pointerDelegate = new PointerStyleDelegate(_platform);
            _pointerInteraction = new UIPointerInteraction(_pointerDelegate);
            AddInteraction(_pointerInteraction);
        }

        /// <summary>Asks UIKit to ask again for the pointer style, after <see cref="Game.IsMouseVisible"/> changed.</summary>
        internal void InvalidatePointerStyle()
        {
            _pointerInteraction?.Invalidate();
        }

        private sealed class PointerStyleDelegate : UIPointerInteractionDelegate
        {
            private readonly iOSGamePlatform _platform;

            public PointerStyleDelegate(iOSGamePlatform platform)
            {
                _platform = platform;
            }

            // Null keeps the system pointer; the hidden style removes it while the pointer is over the view.
            public override UIPointerStyle GetStyleForRegion(UIPointerInteraction interaction, UIPointerRegion region)
            {
                return _platform.IsMouseVisible ? null : UIPointerStyle.CreateHiddenPointerStyle();
            }
        }
    }
}
#endif
