namespace ClearStart;

// The record that tells an early-startup entry the user switched off from one that something else took away, on a file
// of the self-test's own. Neither the registry nor the real record is read or changed, and no startup entry is written.
// What the record leads to is checked in tests/StartupChecks (StartupPlan).
internal static partial class SelfTest
{
    private static object CheckEarlyStartupRecord(string directory, List<string> errors)
    {
        const string mine = "\"C:\\Programs\\ClearStart\\ClearStart.Loader.exe\" --shell";
        const string other = "\"D:\\Dev\\ClearStart\\ClearStart.Loader.exe\" --shell";

        string file = Path.Combine(directory, "early-startup-on-selftest", "record.txt");
        bool recordWorks = false;
        try
        {
            if (File.Exists(file)) File.Delete(file);
            bool none = !EarlyStartup.Recorded(file, mine);
            EarlyStartup.Remember(file, mine);
            bool there = EarlyStartup.Recorded(file, mine) && EarlyStartup.Recorded(file, mine.ToUpperInvariant());
            bool notOthers = !EarlyStartup.Recorded(file, other);
            // Another copy turning its own early startup off leaves this copy's record alone.
            EarlyStartup.Forget(file, other);
            bool kept = EarlyStartup.Recorded(file, mine);
            EarlyStartup.Forget(file, mine);
            bool gone = !File.Exists(file);
            // Forgetting what is not there is not an error.
            EarlyStartup.Forget(file, mine);

            if (!none) errors.Add("Early startup staying on: a record that is not there was read as there");
            if (!there) errors.Add("Early startup staying on: the record was not read back");
            if (!notOthers) errors.Add("Early startup staying on: one copy's record was read as another's");
            if (!kept) errors.Add("Early startup staying on: another copy took this copy's record away");
            if (!gone) errors.Add("Early startup staying on: the record stayed after it was forgotten");
            recordWorks = none && there && notOthers && kept && gone;
        }
        finally
        {
            try
            {
                if (File.Exists(file)) File.Delete(file);
                Directory.Delete(Path.GetDirectoryName(file)!);
            }
            catch (Exception ex)
            {
                Log.Warn("Could not remove the self-test's early-startup record: " + ex.Message);
            }
        }

        return new { recordWorks };
    }
}
