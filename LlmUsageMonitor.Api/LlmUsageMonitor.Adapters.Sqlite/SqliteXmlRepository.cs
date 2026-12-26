using System.Xml.Linq;
using LlmUsageMonitor.Abstractions.Interfaces.Adapters;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.Repositories;

namespace LlmUsageMonitor.Adapters.Sqlite;

/// <summary>
///     Stores the ASP.NET Data Protection key ring in the database. The interface is synchronous, and so is SQLite behind its
///     asynchronous API: waiting here blocks nothing more.
/// </summary>
internal sealed class SqliteXmlRepository(SqliteDatabase database) : IXmlRepository
{
	public IReadOnlyCollection<XElement> GetAllElements()
	{
		return database.Query("SELECT xml FROM data_protection_keys ORDER BY id", row => XElement.Parse(row.Text("xml")), CancellationToken.None).GetAwaiter().GetResult();
	}

	public void StoreElement(XElement element, string friendlyName)
	{
		database.Execute("INSERT INTO data_protection_keys (friendly_name, xml) VALUES ($name, $xml)", CancellationToken.None,
			("$name", friendlyName), ("$xml", element.ToString(SaveOptions.DisableFormatting))).GetAwaiter().GetResult();
	}
}

/// <summary>
///     A key ring kept in memory, for the build-time OpenAPI generation: it never creates the database nor writes keys on the disk.
/// </summary>
internal sealed class TransientXmlRepository : IXmlRepository
{
	private readonly List<XElement> _elements = [];

	public IReadOnlyCollection<XElement> GetAllElements()
	{
		lock (_elements)
		{
			return _elements.Select(element => new XElement(element)).ToList();
		}
	}

	public void StoreElement(XElement element, string friendlyName)
	{
		lock (_elements)
		{
			_elements.Add(new(element));
		}
	}
}

/// <summary>
///     Encrypts the secrets stored with the settings (the ntfy token) with the key ring of <see cref="SqliteXmlRepository" />.
/// </summary>
internal sealed class DataProtectionSecretProtector(IDataProtectionProvider provider) : ISecretProtector
{
	private readonly IDataProtector _protector = provider.CreateProtector("llm-usage-monitor.settings.secrets");

	public string Protect(string value)
	{
		return _protector.Protect(value);
	}

	public string Unprotect(string value)
	{
		return _protector.Unprotect(value);
	}
}
