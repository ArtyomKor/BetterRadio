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
            }
        }

        public void ProjectFinishedGenerating(Project project) { }

        public void ProjectItemFinishedGenerating(ProjectItem projectItem) { }

        public bool ShouldAddProjectItem(string filePath) { return true; }

        public void BeforeOpeningFile(ProjectItem projectItem) { }

        public void RunFinished() { }
    }
}
