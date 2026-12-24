using System.Collections.Generic;
using System.Threading.Tasks;
using Scv.Models.Location;
using JCRegion = JCCommon.Clients.LocationServices.Region;

namespace Scv.Api.Services;

/// <summary>
/// Interface for location service to enable testing.
/// </summary>
public interface ILocationService
{
    /// <summary>
    /// Gets all locations.
    /// </summary>
    /// <param name="includeChildRecords">Whether to include child records.</param>
    /// <returns>Collection of locations.</returns>
    Task<ICollection<Location>> GetLocations(bool includeChildRecords = false);

    /// <summary>
    /// Gets the location short name by location ID.
    /// </summary>
    /// <param name="locationId">The location ID.</param>
    /// <returns>The location short name.</returns>
    Task<string> GetLocationShortName(string locationId);

    /// <summary>
    /// Gets the location name by code.
    /// </summary>
    /// <param name="code">The location code.</param>
    /// <returns>The location name.</returns>
    Task<string> GetLocationName(string code);

    /// <summary>
    /// Gets the location code from ID.
    /// </summary>
    /// <param name="code">The code.</param>
    /// <returns>The location code.</returns>
    Task<string> GetLocationCodeFromId(string code);

    /// <summary>
    /// Gets the location ID from code.
    /// </summary>
    /// <param name="code">The code.</param>
    /// <returns>The location ID.</returns>
    Task<string> GetLocationId(string code);

    /// <summary>
    /// Gets the location agency identifier.
    /// </summary>
    /// <param name="code">The code.</param>
    /// <returns>The agency identifier.</returns>
    Task<string> GetLocationAgencyIdentifier(string code);

    /// <summary>
    /// Gets the region name by code.
    /// </summary>
    /// <param name="code">The code.</param>
    /// <returns>The region name.</returns>
    Task<string> GetRegionName(string code);

    /// <summary>
    /// Gets the region by code.
    /// </summary>
    /// <param name="code">The code.</param>
    /// <returns>The region.</returns>
    Task<JCRegion> GetRegion(string code);

    /// <summary>
    /// Gets the location code by agency identifier code.
    /// </summary>
    /// <param name="agencyIdentifierCd">The agency identifier code.</param>
    /// <returns>The location code.</returns>
    Task<string> GetLocationCodeByAgencyIdentifierCd(string agencyIdentifierCd);

    /// <summary>
    /// Gets the location short name by location code.
    /// </summary>
    /// <param name="code">The location code.</param>
    /// <returns>The location short name, or null if the code is not found.</returns>
    Task<string> GetLocationShortNameByCode(string code);

    /// <summary>
    /// Gets the location with the specified location id.
    /// </summary>
    /// <param name="locationId">The location id.</param>
    /// <returns>The location associated with the specified location id.</returns>
    Task<Location> GetLocationByLocationIdAsync(string locationId);

    /// <summary>
    /// Gets the locations associated with the specified region code.
    /// </summary>
    /// <param name="regionCode">The region code used to find locations.</param>
    /// <returns>A task that represents the asynchronous operation. The task result contains a collection of locations.</returns>
    Task<ICollection<Location>> GetLocationsByRegionCodeAsync(string regionCode);
}
