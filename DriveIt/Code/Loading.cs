using AlgernonCommons.Patching;
using ICities;
using DriveIt.UI;
using DriveIt.Utils;
using System.Collections.Generic;
using UnityEngine;

namespace DriveIt
{
    public class DriveItLoading : PatcherLoadingBase<SettingsPanel, PatcherBase>
    {
        protected override List<AppMode> PermittedModes => new List<AppMode> { AppMode.Game };
        protected override bool CreatedChecksPassed() { return true; }
        public override void OnLevelUnloading()
        {
            if (gameObject != null)
            {
                Object.Destroy(gameObject);
                gameObject = null;
            }
            base.OnLevelUnloading();
        }

        protected override void LoadedActions(LoadMode mode)
        {
            base.LoadedActions(mode);
            if (!gameObject)
            {
                DriveCommon.Initialize(); // Load and init custom assets

                gameObject = new GameObject(Utils.DriveCommon.MOD_NAME);
                gameObject.AddComponent<MainPanel>();
                gameObject.AddComponent<DriveButton>();
                gameObject.AddComponent<DriveController>();
                gameObject.AddComponent<DriveCam>();
#if DRIVEIT_DEBUG
                gameObject.AddComponent<StateProbe>();
#endif
            }
        }

        public override void OnCreated(ILoading loading)
        {
            base.OnCreated(loading);
            ModSupport.Initialize();
        }

        private GameObject gameObject = null;
    }
}
