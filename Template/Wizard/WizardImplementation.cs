using System;
using System.Collections.Generic;
using System.Windows.Forms;
using EnvDTE;
using Microsoft.VisualStudio.TemplateWizard;

namespace BetterRadioAddonWizard
{
    public class WizardImplementation : IWizard
    {
        public void RunStarted(
            object automationObject,
            Dictionary<string, string> replacementsDictionary,
            WizardRunKind runKind,
            object[] customParams)
        {
            string projectName = "BetterRadioAddon";
            string value;
            if (replacementsDictionary.TryGetValue("$projectname$", out value) &&
                !string.IsNullOrWhiteSpace(value))
            {
                projectName = value.Trim();
            }
            else if (replacementsDictionary.TryGetValue("$safeprojectname$", out value) &&
                     !string.IsNullOrWhiteSpace(value))
            {
                projectName = value.Trim();
            }

            using (var form = new ConfigForm(projectName))
            {
                if (form.ShowDialog() != DialogResult.OK)
                    throw new WizardCancelledException("Cancelled by user.");

                ConfigResult result = form.Result;
                replacementsDictionary["$modName$"] = result.ModName;
                replacementsDictionary["$modAuthor$"] = result.ModAuthor;
                replacementsDictionary["$modVersion$"] = result.ModVersion;
                replacementsDictionary["$year$"] = DateTime.Now.Year.ToString();
                replacementsDictionary["$supportedGame$"] = result.SupportedGame;
                replacementsDictionary["$managedPath$"] = result.ManagedPath;
                replacementsDictionary["$betterRadioDll$"] = result.BetterRadioDll;
                replacementsDictionary["$mscModsPath$"] = result.MscModsPath;
                replacementsDictionary["$mwcModsPath$"] = result.MwcModsPath;
                replacementsDictionary["$extraReferences$"] = result.ExtraReferences;
                replacementsDictionary["$modSettingsRegistration$"] = result.ModSettingsRegistration;
                replacementsDictionary["$modSettingsMethod$"] = result.ModSettingsMethod;
                bool oldApi = result.StationApi == "radio";
                replacementsDictionary["$stationBaseClass$"] = oldApi ? "RadioStation" : "TrackListStation";
                replacementsDictionary["$stationMethods$"] = oldApi ? OldStationMethods : NewStationMethods;
            }
        }

        private const string NewStationMethods =
            "        public override TrackBatch FetchTracks(int maxTracks)\r\n" +
            "        {\r\n" +
            "            var batch = new TrackBatch();\r\n" +
            "            for (int i = 0; i < maxTracks; i++)\r\n" +
            "            {\r\n" +
            "                // TODO: replace with a real HTTP(S) track URL.\r\n" +
            "                _trackNumber++;\r\n" +
            "                batch.Add(\r\n" +
            "                    \"https://example.com/track\" + _trackNumber + \".mp3\",\r\n" +
            "                    \"Example Track \" + _trackNumber,\r\n" +
            "                    \"Example Artist\",\r\n" +
            "                    \"mp3\",\r\n" +
            "                    0);\r\n" +
            "            }\r\n" +
            "            // For a bounded playlist instead set:\r\n" +
            "            // batch.IsPlaylist = true;\r\n" +
            "            // batch.PlaylistComplete = true; // on the last batch\r\n" +
            "            return batch;\r\n" +
            "        }";

        private const string OldStationMethods =
            "        public override bool Start(StationContext context)\r\n" +
            "        {\r\n" +
            "            if (!context.Audio.StartUrlQueue())\r\n" +
            "            {\r\n" +
            "                context.ReportError(\"Failed to start URL queue\");\r\n" +
            "                return false;\r\n" +
            "            }\r\n" +
            "            _trackNumber++;\r\n" +
            "            context.Audio.EnqueueTrack(new StationTrack(\r\n" +
            "                \"track\" + _trackNumber,\r\n" +
            "                \"https://example.com/track\" + _trackNumber + \".mp3\",\r\n" +
            "                \"mp3\",\r\n" +
            "                \"Example Track \" + _trackNumber,\r\n" +
            "                \"Example Artist\",\r\n" +
            "                0));\r\n" +
            "            return true;\r\n" +
            "        }\r\n" +
            "\r\n" +
            "        public override void Stop()\r\n" +
            "        {\r\n" +
            "            if (Context != null) Context.Audio.Stop();\r\n" +
            "        }";

        public void ProjectFinishedGenerating(Project project) { }

        public void ProjectItemFinishedGenerating(ProjectItem projectItem) { }

        public bool ShouldAddProjectItem(string filePath) { return true; }

        public void BeforeOpeningFile(ProjectItem projectItem) { }

        public void RunFinished() { }
    }
}
