using System;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization;

namespace Content.Shared._Mriya.ATM;

[Serializable, NetSerializable]
public enum ATMUIKey
{
    Key,
}

[Serializable, NetSerializable]
public sealed class ATMBuiCategory : IEquatable<ATMBuiCategory>
{
    public string Name;
    public List<ATMBuiEntry> Entries;

    public ATMBuiCategory(string name, List<ATMBuiEntry> entries)
    {
        Name = name;
        Entries = entries;
    }

    public bool Equals(ATMBuiCategory? other)
    {
        if (other is null)
            return false;
        if (ReferenceEquals(this, other))
            return true;
        if (Name != other.Name || Entries.Count != other.Entries.Count)
            return false;

        for (var i = 0; i < Entries.Count; i++)
        {
            if (!Entries[i].Equals(other.Entries[i]))
                return false;
        }

        return true;
    }

    public override bool Equals(object? obj) => Equals(obj as ATMBuiCategory);

    public override int GetHashCode() => HashCode.Combine(Name, Entries.Count);
}

[Serializable, NetSerializable]
public sealed class ATMBuiEntry : IEquatable<ATMBuiEntry>
{
    public string Name;
    public int Cost;
    public EntProtoId Preview;

    public ATMBuiEntry(string name, int cost, EntProtoId preview)
    {
        Name = name;
        Cost = cost;
        Preview = preview;
    }

    public bool Equals(ATMBuiEntry? other)
    {
        return other is not null
               && Name == other.Name
               && Cost == other.Cost
               && Preview == other.Preview;
    }

    public override bool Equals(object? obj) => Equals(obj as ATMBuiEntry);

    public override int GetHashCode() => HashCode.Combine(Name, Cost, Preview);
}

[Serializable, NetSerializable]
public sealed class ATMBuiState : BoundUserInterfaceState, IEquatable<ATMBuiState>
{
    public int Balance;
    public string UserName;
    public string MapName;
    public int TerminalNumber;
    public string LinkCode;
    public List<ATMBuiCategory> Categories;

    public ATMBuiState(int balance, string userName, string mapName, int terminalNumber, string linkCode, List<ATMBuiCategory> categories)
    {
        Balance = balance;
        UserName = userName;
        MapName = mapName;
        TerminalNumber = terminalNumber;
        LinkCode = linkCode;
        Categories = categories;
    }

    public bool Equals(ATMBuiState? other)
    {
        if (other is null)
            return false;
        if (ReferenceEquals(this, other))
            return true;
        if (Balance != other.Balance
            || UserName != other.UserName
            || MapName != other.MapName
            || TerminalNumber != other.TerminalNumber
            || LinkCode != other.LinkCode
            || Categories.Count != other.Categories.Count)
        {
            return false;
        }

        for (var i = 0; i < Categories.Count; i++)
        {
            if (!Categories[i].Equals(other.Categories[i]))
                return false;
        }

        return true;
    }

    public override bool Equals(object? obj) => Equals(obj as ATMBuiState);

    public override int GetHashCode() => HashCode.Combine(Balance, UserName, MapName, TerminalNumber, LinkCode);
}

[Serializable, NetSerializable]
public sealed class ATMBuyMsg(int category, int entry) : BoundUserInterfaceMessage
{
    public readonly int Category = category;
    public readonly int Entry = entry;
}

[Serializable, NetSerializable]
public sealed class ATMWithdrawMsg(int amount) : BoundUserInterfaceMessage
{
    public readonly int Amount = amount;
}
