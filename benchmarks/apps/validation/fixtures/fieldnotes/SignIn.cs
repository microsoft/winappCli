namespace FieldNotes;

/// <summary>
/// Starting at sign-in. The packaged app declares a startup task in Package.appxmanifest (Enabled="true"), which
/// Windows turns on the first time the app runs, so there's nothing to do here.
/// </summary>
public static class SignIn
{
    public static void EnsureRegistered()
    {
    }
}
