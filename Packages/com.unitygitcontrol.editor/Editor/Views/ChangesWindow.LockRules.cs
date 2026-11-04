using System;
using System.IO;
using UnityEngine.UIElements;
using UnityGitControl.Core;

namespace UnityGitControl.Editor
{
    public sealed partial class ChangesWindow
    {
        private Button reviewFileRule, reviewTypeRule, applyRule, cancelRule;
        private Label ruleNotice;
        private LockRuleReview lockRule;
        private bool readingRule;

        private void CreateLockRuleControls(VisualElement parent)
        {
            WorkspaceUI.Cell(parent, "ugc-section", "Mark as lockable");
            var options = WorkspaceUI.Box(parent, "ugc-actions");
            reviewFileRule = new Button(() => ReviewLockRule(false)) { name = "rule-file", text = "This file…" };
            reviewTypeRule = new Button(() => ReviewLockRule(true)) { name = "rule-type", text = "All files of this type…" };
            options.Add(reviewFileRule); options.Add(reviewTypeRule);
            ruleNotice = TextLabel(); ruleNotice.name = "rule-notice"; parent.Add(ruleNotice);
            var actions = WorkspaceUI.Box(parent, "ugc-actions");
            applyRule = new Button(ApplyLockRule) { name = "rule-apply", text = "Write rule to .gitattributes" };
            cancelRule = new Button(() => SetRule(null, "Rule review closed.")) { name = "rule-cancel", text = "Cancel" };
            actions.Add(applyRule); actions.Add(cancelRule);
            SetRule(null, "Choose a scope to preview a local Git attribute rule.");
        }

        private void UpdateLockRuleControls(string path, bool idle)
        {
            if (lockRule != null && path != lockRule.Path) SetRule(null, "Selection changed. Review the rule again.");
            reviewFileRule.SetEnabled(idle && !readingRule && path != null);
            string extension = Path.GetExtension(path);
            reviewTypeRule.text = string.IsNullOrEmpty(extension) ? "All files of this type…" : "All " + extension + " files…";
            reviewTypeRule.SetEnabled(idle && !readingRule && !string.IsNullOrEmpty(extension));
            applyRule.SetEnabled(idle && !readingRule && lockRule?.NeedsChange == true);
        }

        private void SetRule(LockRuleReview review, string notice)
        {
            lockRule = review;
            applyRule.parent.style.display = review?.NeedsChange == true ? DisplayStyle.Flex : DisplayStyle.None;
            ruleNotice.text = notice;
        }

        private async void ReviewLockRule(bool byExtension)
        {
            string path = SelectedLockPath();
            if (path == null || readingRule || RepositorySession.Busy) return;
            int version = viewVersion;
            readingRule = true;
            SetRule(null, "Checking local Git attributes…");
            try
            {
                var review = await RepositorySession.RunLockRules(git => git.Review(path, byExtension));
                if (version != viewVersion) return;
                if (SelectedLockPath() != path) { SetRule(null, "Selection changed. Review the rule again."); return; }
                string scope = byExtension ? "All existing and future " + Path.GetExtension(path) +
                    " files in this repository, including extension case variants. More specific directory rules can override this." : "Only " + path;
                string details = review.NeedsChange ? scope + "\nAppend to the root .gitattributes:\n" + review.Rule +
                    "\nThe LFS storage filter stays as configured. Acquiring a remote lock is a separate action." : "This rule is already present.";
                if (!review.UsesLfs) details += "\nThis asset also needs LFS tracking before you can acquire its lock in Unity.";
                SetRule(review, details);
            }
            catch (Exception ex) { if (version == viewVersion) SetRule(null, ex.Message); }
            finally { readingRule = false; if (version == viewVersion) UpdateLockControls(); }
        }

        private async void ApplyLockRule()
        {
            var review = lockRule;
            if (review?.NeedsChange != true || readingRule || RepositorySession.Busy || SelectedLockPath() != review.Path) return;
            int version = viewVersion;
            readingRule = true;
            SetRule(null, "Updating the root .gitattributes…");
            try
            {
                var message = await RepositorySession.RunLockRules(git => git.Apply(review));
                if (version == viewVersion) SetRule(null, message);
            }
            catch (Exception ex) { if (version == viewVersion) SetRule(null, ex.Message); }
            finally
            {
                eligibilitySnapshot = null;
                readingRule = false;
                if (version == viewVersion) UpdateLockControls();
            }
        }
    }
}
