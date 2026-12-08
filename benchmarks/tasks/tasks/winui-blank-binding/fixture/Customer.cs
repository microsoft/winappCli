namespace Customers;

public sealed class Customer
{
__PROPS__
    public Address Address { get; set; } = new();
}

public sealed class Address
{
    public string Street { get; set; } = "";
    public string City { get; set; } = "";
}
