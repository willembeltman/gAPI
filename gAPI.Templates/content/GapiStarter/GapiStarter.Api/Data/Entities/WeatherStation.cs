using gAPI.Core.Attributes;
using System.ComponentModel.DataAnnotations;

namespace GapiStarter.Api.Data.Entities;

// A small shared catalogue: signed-in users can manage weather stations.
[IsAuthorized]
[Title("Weather stations")]
public class WeatherStation
{
    [Key]
    public int Id { get; set; }

    [Required]
    [StringLength(100)]
    [IsName]
    [Title("Name")]
    public string Name { get; set; } = string.Empty;

    [Required]
    [StringLength(100)]
    [Title("City")]
    public string City { get; set; } = string.Empty;
}
