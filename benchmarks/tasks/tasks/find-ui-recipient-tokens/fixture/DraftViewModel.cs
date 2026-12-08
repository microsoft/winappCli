using System.Collections.ObjectModel;

namespace MailDraft;

public sealed class Contact
{
    public Contact(string name, string email)
    {
        Name = name;
        Email = email;
    }

    public string Name { get; }

    public string Email { get; }

    public override string ToString() => $"{Name} <{Email}>";
}

// The message being written. Recipients holds what the To field resolved to.
public sealed class DraftViewModel
{
    public ObservableCollection<object> Recipients { get; } = new();

    // The people in the user's address book, loaded when the window opens.
    public IReadOnlyList<Contact> AddressBook { get; } = new Contact[]
    {
        new("Ana Ruiz", "ana.ruiz@contoso.com"), new("Ben Okafor", "ben.okafor@contoso.com"),
        new("Chen Wei", "chen.wei@contoso.com"), new("Dana Levi", "dana.levi@contoso.com"),
        new("Eli Novak", "eli.novak@contoso.com"), new("Farah Haddad", "farah.haddad@contoso.com"),
    };

    public string Subject { get; set; } = "";

    public string Body { get; set; } = "";

    public void Send()
    {
        // Sending is handled by the mail service in the full app.
    }
}
