using Microsoft.AspNetCore.Mvc;

// For more information on enabling Web API for empty projects, visit https://go.microsoft.com/fwlink/?LinkID=397860

namespace SevafusaAPI.Controllers
{
    [Route("liq")]
    [ApiController]
    public class LiquidacionController : ControllerBase
    {
        private readonly IConfiguration _configuration;

        public LiquidacionController(IConfiguration configuration)
        {
            _configuration = configuration;
        }
        // GET: api/<LiquidacionController>
        [HttpGet("{fechaIni}/{fechaFin}")]
        [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(Dictionary<string, Dictionary<int, List<Dispensario>>>))]
        [ProducesResponseType(StatusCodes.Status400BadRequest)]
        [ProducesResponseType(StatusCodes.Status500InternalServerError)]
        public IActionResult Get(string fechaIni, string fechaFin)
        {
            try
            {
                return Ok(new Liquidacion(_configuration).ObtenerLiq(DateTime.Parse(fechaIni.Replace("-", "/")), DateTime.Parse(fechaFin.Replace("-", "/"))));
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ex.Message);
            }
            catch (Exception ex)
            {
                return StatusCode(StatusCodes.Status500InternalServerError, ex.Message);
            }
        }
    }
}
