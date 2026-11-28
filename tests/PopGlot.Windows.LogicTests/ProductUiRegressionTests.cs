using System.IO;
using System.Windows;
using System.Windows.Controls;
using PopGlot.Windows.Sections;
using PopGlot.Windows.Services;

namespace PopGlot.Windows.LogicTests;

internal static partial class Program
{
    private static void ProductWorkbenchEditsInvalidateResult()
    {
        EnsureApplication();
        var (section, dir) = NewIsolatedTranslateSection();
        try
        {
            section.FocusTranslate("original source", "zh-CN", "en", "已完成的译文", TranslationSessionState.Completed);
            Equal(TranslateUiPhase.Completed, section.CurrentState.Phase);
            True(section.StarButton.IsEnabled, "a completed restored translation can be saved");
            var priorEpoch = section.CurrentEpoch;
            section.InputBox.Text = "different source";
            True(section.CurrentEpoch > priorEpoch, "editing source must invalidate old callbacks");
            Equal(string.Empty, section.CurrentState.FinalText);
            Equal(string.Empty, section.ResultBox.Text);
            True(!section.StarButton.IsEnabled, "old translation must not be saved under new source");
        }
        finally
        {
            ProfileManager.ResetForTests();
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    private static void ProductWorkbenchPartialAllowsManualCopyOnly()
    {
        EnsureApplication();
        var (section, dir) = NewIsolatedTranslateSection();
        try
        {
            section.FocusTranslate("original source", "zh-CN", "en", "已收到的部分译文", TranslationSessionState.Cancelled);
            Equal(TranslateUiPhase.Partial, section.CurrentState.Phase);
            True(((Button)section.FindName("TranslateResultCopyButton")).IsEnabled,
                "cancelled visible text remains manually copyable");
            True(!((Button)section.FindName("TranslateResultSpeakButton")).IsEnabled && !section.StarButton.IsEnabled,
                "copy access must not open speech or vocabulary side effects for partial text");
        }
        finally
        {
            ProfileManager.ResetForTests();
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }




}
