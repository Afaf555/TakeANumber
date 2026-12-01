using System.ComponentModel.DataAnnotations;

namespace API.DTOs;
public class ResetPasswordDto
{
    [Required]
    public string NewPassword { get; set; }="";
}