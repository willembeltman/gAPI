using gAPI.Core.Attributes;
using gAPI.Core.Interfaces;
using System.ComponentModel.DataAnnotations;

namespace GapiStarter.Shared.Public.Dtos;

[IsAuthorized]
[Title("Weather stations")]
public class WeatherStation : ICrudEntity
{
    [Key]
    public int Id { get; set; }
    [Title("Name")]
    [IsName]
    [Required(AllowEmptyStrings = false)]
    [StringLength(100, MinimumLength = 0)]
    public string Name { get; set; } = string.Empty;
    [Title("City")]
    [Required(AllowEmptyStrings = false)]
    [StringLength(100, MinimumLength = 0)]
    public string City { get; set; } = string.Empty;
    [IsReadOnly]
    public bool CanUpdate { get; set; }
    [IsReadOnly]
    public bool CanDelete { get; set; }
    public override string ToString() => string.Join(" ", new string[] { ("" + Name + "") });
}