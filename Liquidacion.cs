using FirebirdSql.Data.FirebirdClient;
using System.Data;
using System.Reflection.PortableExecutable;
using System.Text.RegularExpressions;

namespace SevafusaAPI
{

    public class Liquidacion
    {
        IConfiguration configuration;

        public Liquidacion(IConfiguration configuration)
        {
            this.configuration = configuration;
        }

        public Dictionary<string, Dictionary<string, object>> ObtenerLiq(DateTime fechaIni, DateTime fechaFin)
        {
            int estacion = configuration.GetValue<int>("Estacion");
            string rutaBdGasolinera = configuration.GetValue<string>("RutaBdGasolinera") ?? string.Empty;
            string rutaBdConsola = configuration.GetValue<string>("RutaBdConsola") ?? string.Empty;
            string rutaBdVentas = configuration.GetValue<string>("RutaBdVentas") ?? string.Empty;
            string origenBd = configuration.GetValue<string>("DataSource") ?? "localhost";

            FbConnection connectiongasolinera = new($"User=SYSDBA;Password=masterkey;Database={rutaBdGasolinera};DataSource={origenBd};SqlDialect=1;Charset=ISO8859_1;");
            FbConnection connectionconsola = new($"User=SYSDBA;Password=masterkey;Database={rutaBdConsola};DataSource={origenBd};SqlDialect=1;Charset=ISO8859_1;");
            FbConnection connectionventas = new($"User=SYSDBA;Password=masterkey;Database={rutaBdVentas};DataSource={origenBd};SqlDialect=1;Charset=ISO8859_1;");

            connectiongasolinera.Open();
            connectionconsola.Open();
            connectionventas.Open();

            FbCommand command = new("SELECT L.FECHA, L.TURNO, L.ISLA, L.COMBUSTIBLE, C.NOMBRE, L.PRECIO_CIVA, SUM(L.CANTIDAD) AS CANTIDAD, SUM(L.IMPORTE)  AS IMPORTE FROM DGASDLIQC L JOIN DGASTCMB C ON L.COMBUSTIBLE = C.CLAVE " +
                "WHERE L.ESTACION = @ESTACION AND L.FECHA BETWEEN @FECHAINI AND @FECHAFIN AND(L.CANTIDAD > 0 OR EXISTS(" +
                "SELECT 1 FROM DGASDLIQA A  WHERE A.ESTACION = L.ESTACION AND A.FECHA = L.FECHA AND A.TURNO = L.TURNO AND A.ISLA = L.ISLA " +
                "GROUP BY A.ESTACION, A.FECHA, A.TURNO, A.ISLA HAVING SUM(A.VENTA) > 0) OR EXISTS(" +
                "SELECT 1 FROM DGASDLIQP P WHERE P.ESTACION = L.ESTACION AND P.TURNO = L.TURNO AND P.FOLIO = L.FOLIO AND P.IMPORTE > 0))" +
                "GROUP BY L.FECHA, L.TURNO, L.ISLA, L.COMBUSTIBLE, C.NOMBRE, L.PRECIO_CIVA", connectiongasolinera);

            command.Parameters.AddWithValue("@ESTACION", estacion);
            command.Parameters.AddWithValue("@FECHAINI", fechaIni);
            command.Parameters.AddWithValue("@FECHAFIN", fechaFin);

            FbDataReader reader = command.ExecuteReader();

            DateTime fecha = DateTime.MinValue;
            int idDisp = 0, turno = 0;
            float totAju = 0;

            Dictionary<string, Dictionary<string, object>> dias = new();
            Dictionary<string, object> turnos = new();
            List<Dispensario> dispensarios = new();
            Dispensario disp = new();
            bool inic = false;
            Dictionary<int, string> combustibles = ObtenerCombustibles(connectiongasolinera);

            while (reader.Read())
            {
                if (!inic)
                {
                    fecha = reader.GetDateTime(0);
                    turno = reader.GetInt32(1);
                    idDisp = reader.GetInt32(2);
                    inic = true;

                    disp = ObtenerDisp(estacion, fecha, turno, idDisp, connectiongasolinera);
                }

                if (idDisp != reader.GetInt32(2) || turno != reader.GetInt32(1) || fecha != reader.GetDateTime(0))
                {
                    disp.Productos = ObtenerProd(estacion, fecha, turno, idDisp, connectiongasolinera);
                    disp.TiposDePago = ObtenerTiposdePago(estacion, fecha, turno, idDisp, totAju, connectiongasolinera);
                    totAju = 0;
                    dispensarios.Add(disp);

                    if (turno != reader.GetInt32(1) || fecha != reader.GetDateTime(0))
                    {
                        turnos.Add(turno.ToString(), dispensarios);
                        dispensarios = new();
                    }

                    if (fecha != reader.GetDateTime(0))
                    {
                        turnos["Credito"] = ObtenerCreditoDia(estacion, fecha, connectiongasolinera, connectionventas);
                        turnos["Existencias"] = ObtenerExistenciasCombustible(fecha, combustibles, connectiongasolinera, connectionconsola);
                        turnos["Compras"] = ObtenerComprasCombustible(fecha, combustibles, connectiongasolinera, connectionconsola);
                        turnos["Cobranza"] = ObtenerClientesCobranza(fecha, connectionventas);
                        dias.Add(fecha.ToShortDateString(), turnos);
                        turnos = new();
                    }

                    fecha = reader.GetDateTime(0);
                    turno = reader.GetInt32(1);
                    idDisp = reader.GetInt32(2);

                    disp = ObtenerDisp(estacion, fecha, turno, idDisp, connectiongasolinera);
                }


                ObtenerAjuste(estacion, fecha, turno, idDisp, reader.GetInt32(3), (float)Math.Round(reader.GetFloat(5), 6), connectiongasolinera, out float ajuLts, out float ajuImp);
                totAju += ajuImp;

                disp.Combustibles.Add(new()
                {
                    IdComb = reader.GetInt32(3),
                    NombreComb = reader.GetString(4),
                    Precio = (float)Math.Round(reader.GetFloat(5), 2),
                    Volumen = (float)Math.Round(reader.GetFloat(6) - ajuLts, 2),
                    Importe = (float)Math.Round(reader.GetFloat(7) - ajuImp, 2)
                });
                
            }

            if (disp.Combustibles.Count > 0)
            {
                disp.Productos = ObtenerProd(estacion, fecha, turno, idDisp, connectiongasolinera);
                disp.TiposDePago = ObtenerTiposdePago(estacion, fecha, turno, idDisp, totAju, connectiongasolinera);
                dispensarios.Add(disp);
                turnos.Add(turno.ToString(), dispensarios);
                turnos["Credito"] = ObtenerCreditoDia(estacion, fecha, connectiongasolinera, connectionventas);
                turnos["Existencias"] = ObtenerExistenciasCombustible(fecha, combustibles, connectiongasolinera, connectionconsola);
                turnos["Compras"] = ObtenerComprasCombustible(fecha, combustibles, connectiongasolinera, connectionconsola);
                turnos["Cobranza"] = ObtenerClientesCobranza(fecha, connectionventas);
                dias.Add(fecha.ToShortDateString(), turnos);
            }

            reader.Close();
            connectiongasolinera.Close();
            connectionconsola.Close();
            connectionventas.Close();

            return dias;
        }

        public Dispensario ObtenerDisp(int estacion, DateTime fecha, int turno, int idDisp, FbConnection cnx)
        {
            FbCommand cmdDisp = new("SELECT L.DESPACHADOR,D.NOMBRE FROM DGASLIQG L, DGASDESP D WHERE L.ESTACION=@ESTACION AND L.FECHA=@FECHA AND L.TURNO=@TURNO AND L.ISLA=@ISLA AND L.DESPACHADOR=D.CLAVE", cnx);

            cmdDisp.Parameters.AddWithValue("@ESTACION", estacion);
            cmdDisp.Parameters.AddWithValue("@FECHA", fecha);
            cmdDisp.Parameters.AddWithValue("@TURNO", turno);
            cmdDisp.Parameters.AddWithValue("@ISLA", idDisp);

            FbDataReader reader = cmdDisp.ExecuteReader();

            reader.Read();

            Dispensario disp = new()
            {
                Id = idDisp,
                IdDespachador = reader.GetInt32(0),
                NombreDespachador = reader.GetString(1)
            };

            reader.Close();

            return disp;
        }

        public void ObtenerAjuste(int estacion, DateTime fecha, int turno, int idDisp, int combustible, float precio, FbConnection cnx, out float ajusteLitros, out float ajusteImporte)
        {
            FbCommand cmdDisp = new("SELECT COALESCE(SUM(D.DIFERENCIA),0) AS REAL1, COALESCE(SUM(D.TOTAL),0) AS REAL2 FROM DGASAJUD2 D, DGASAJUD M " +
                                              "WHERE M.ESTACION=D.ESTACION AND M.FECHA=D.FECHA AND D.ESTACION=@ESTACION AND D.FECHA=@FECHA AND D.COMBUSTIBLE=@COMBUSTIBLE", cnx);

            cmdDisp.Parameters.AddWithValue("@COMBUSTIBLE", combustible);
            cmdDisp.Parameters.AddWithValue("@ESTACION", estacion);
            cmdDisp.Parameters.AddWithValue("@FECHA", fecha);


            FbDataReader reader = cmdDisp.ExecuteReader();

            reader.Read();

            ajusteLitros = reader.GetFloat(0);
            ajusteImporte = reader.GetFloat(1);

            reader.Close();

            cmdDisp = new("SELECT COALESCE(((SUM(IMPORTE) * 100) / (SELECT SUM(IMPORTE) FROM DGASDLIQC WHERE ESTACION =@ESTACION " +
                                    "AND FECHA = @FECHA AND COMBUSTIBLE = @COMBUSTIBLE)),0) AS Real1 FROM DGASDLIQC " +
                                    "WHERE ESTACION = @ESTACION AND FECHA = @FECHA AND COMBUSTIBLE = @COMBUSTIBLE " +
                                    "AND ISLA = @ISLA AND TURNO = @TURNO AND ABS(PRECIO_CIVA - @PRECIO) < 0.000001", cnx);


            cmdDisp.Parameters.AddWithValue("@COMBUSTIBLE", combustible);
            cmdDisp.Parameters.AddWithValue("@ESTACION", estacion);
            cmdDisp.Parameters.AddWithValue("@FECHA", fecha);
            cmdDisp.Parameters.AddWithValue("@ISLA", idDisp);
            cmdDisp.Parameters.AddWithValue("@TURNO", turno);
            cmdDisp.Parameters.Add("@PRECIO", FbDbType.Float).Value = precio;

            reader = cmdDisp.ExecuteReader();

            reader.Read();

            float factor = reader.GetFloat(0) / 100;

            reader.Close();

            if (factor > 0.001)
            {
                ajusteLitros *= factor;
                ajusteImporte *= factor;
            }
            else
            {
                ajusteLitros = 0;
                ajusteImporte = 0;
            }
        }

        public List<Producto> ObtenerProd(int estacion, DateTime fecha, int turno, int idDisp, FbConnection cnx)
        {
            FbCommand cmdDisp = new("SELECT L.PRODUCTO, P.DESCRIPCION, SUM(L.SALD_INI), SUM(L.ENTRADAS), SUM(L.DEVOL), SUM(L.SALD_FIN), SUM(L.VENTA), SUM(L.PRECIO_CIVA)," +
                                              "SUM(L.IMPORTE) FROM DGASDLIQA L, DGASPROD P WHERE L.ESTACION=@ESTACION AND L.FECHA=@FECHA AND L.ISLA=@ISLA AND L.TURNO=@TURNO " +
                                              "AND L.VENTA>0 AND L.PRODUCTO=P.CLAVE GROUP BY PRODUCTO, DESCRIPCION", cnx);

            cmdDisp.Parameters.AddWithValue("@ESTACION", estacion);
            cmdDisp.Parameters.AddWithValue("@FECHA", fecha);
            cmdDisp.Parameters.AddWithValue("@TURNO", turno);
            cmdDisp.Parameters.AddWithValue("@ISLA", idDisp);

            FbDataReader reader = cmdDisp.ExecuteReader();

            List<Producto> listaProd = new();

            while (reader.Read())
            {
                listaProd.Add(new()
                {
                    IdProducto = reader.GetInt32(0),
                    NombreProducto = reader.GetString(1),
                    SaldoInicial = (float)Math.Round(reader.GetFloat(2), 2),
                    Entradas = (float)Math.Round(reader.GetFloat(3), 2),
                    Devolucion = (float)Math.Round(reader.GetFloat(4), 2),
                    SaldoFinal = (float)Math.Round(reader.GetFloat(5), 2),
                    Ventas = (float)Math.Round(reader.GetFloat(6), 2),
                    Precio = (float)Math.Round(reader.GetFloat(7), 2),
                    Importe = (float)Math.Round(reader.GetFloat(8), 2)
                });
            }

            return listaProd;
        }

        public List<TipoPago> ObtenerTiposdePago(int estacion, DateTime fecha, int turno, int idDisp, float totAju, FbConnection cnx)
        {
            bool AjuApli = false;
            FbCommand cmdDisp = new("SELECT P.CLAVE_PAGO, T.DESCRIPCION, T.CLASE, SUM(P.IMPORTE) FROM DGASDLIQP P, DGASTPAG T WHERE P.ESTACION=@ESTACION AND P.FOLIO=(" +
                                              "SELECT FOLIO FROM DGASLIQG WHERE ESTACION = @ESTACION AND FECHA = @FECHA AND ISLA = @ISLA AND TURNO = @TURNO) " +
                                              "AND P.CLAVE_PAGO = T.CLAVE AND P.IMPORTE > 0 GROUP BY P.CLAVE_PAGO, T.DESCRIPCION, T.CLASE", cnx);

            cmdDisp.Parameters.AddWithValue("@ESTACION", estacion);
            cmdDisp.Parameters.AddWithValue("@FECHA", fecha);
            cmdDisp.Parameters.AddWithValue("@TURNO", turno);
            cmdDisp.Parameters.AddWithValue("@ISLA", idDisp);

            FbDataReader reader = cmdDisp.ExecuteReader();

            List<TipoPago> listaTPag = new();

            while (reader.Read())
            {
                listaTPag.Add(new()
                {
                    IdTipoPago = Convert.ToInt32(reader.GetString(0)),
                    NombreTipoPago = reader.GetString(1),
                    Importe = (float)Math.Round(reader.GetFloat(3) - (reader.GetString(2).ToUpper() == "EFECTIVO" ? totAju : 0), 2)
                }); ;
                AjuApli = AjuApli || reader.GetString(2).ToUpper() == "EFECTIVO";
            }

            if (!AjuApli && totAju > 0)
            {
                cmdDisp = new("SELECT FIRST 1 CLAVE, DESCRIPCION FROM DGASTPAG WHERE CLASE = @CLASE ORDER BY CLAVE", cnx);
                cmdDisp.Parameters.AddWithValue("@CLASE", "Efectivo");
                reader = cmdDisp.ExecuteReader();
                reader.Read();
                listaTPag.Add(new()
                {
                    IdTipoPago = Convert.ToInt32(reader.GetString(0)),
                    NombreTipoPago = reader.GetString(1),
                    Importe = (float)Math.Round(-totAju, 2)
                }); ;
            }

            return listaTPag;
        }

        public List<ClienteCredito> ObtenerCreditoDia(int estacion, DateTime fecha, FbConnection cnxgasolinera, FbConnection cnxventas)
        {
            FbCommand cmd = new("SELECT CLIENTE, SUM(TOTAL) AS TOTAL FROM (" +
                "SELECT CLIENTE, SUM(TOTAL) AS TOTAL FROM DGASTRAN WHERE ESTACION = @ESTACION AND FECHA = @FECHA AND TIPOVENTA = 'CR' AND ESTATUS = 'A' AND TOTAL != 0 GROUP BY CLIENTE UNION ALL " +
                "SELECT CLIENTE, SUM(IMPORTE) AS TOTAL FROM DGASVALE WHERE ESTACION = @ESTACION AND FECHA = @FECHA AND IMPORTE != 0 GROUP BY CLIENTE) X " +
                "GROUP BY CLIENTE ORDER BY CLIENTE", cnxgasolinera);

            cmd.Parameters.AddWithValue("@ESTACION", estacion);
            cmd.Parameters.AddWithValue("@FECHA", fecha);

            FbDataReader reader = cmd.ExecuteReader();
            List<ClienteCredito> listaClientesCr= new();

            while (reader.Read())
            {
                listaClientesCr.Add(new()
                {
                    IdCliente = reader.GetInt32(0),
                    NombreCliente = ObtenerNombreCliente(reader.GetInt32(0), cnxventas),
                    Importe = (float)Math.Round(reader.GetFloat(1), 2)
                }); ;
            }

            cmd.Dispose();
            reader.Close();
            return listaClientesCr;
        }

        public string ObtenerNombreCliente(int noclie, FbConnection cnxventas)
        {
            FbCommand cmd = new("SELECT NOMBRE FROM DGENCLIE WHERE NOCLIE = @NOCLIE", cnxventas);
            cmd.Parameters.AddWithValue("@NOCLIE", noclie);
            FbDataReader reader = cmd.ExecuteReader();
            
            reader.Read();
            string nombre = reader.GetString(0);
            reader.Close();
            cmd.Dispose();
            return nombre;
        }

        public Dictionary<int, string> ObtenerCombustibles(FbConnection cnxgasolinera)
        {
            Dictionary<int, string> combustibles = new();
            FbCommand cmd = new FbCommand("SELECT CLAVE, NOMBRE FROM DGASTCMB", cnxgasolinera);
            FbDataReader reader = cmd.ExecuteReader();
            while (reader.Read())
                combustibles[reader.GetInt32(0)] = reader.GetString(1);
            cmd.Dispose();
            reader.Close();
            return combustibles;
        }

        public List<ExistenciaCombustible> ObtenerExistenciasCombustible(DateTime fecha, Dictionary<int, string> combustibles, FbConnection cnxgasolinera, FbConnection cnxconsola)
        {

            FbCommand cmd = new("SELECT COMBUSTIBLE, COALESCE(SUM(VOLUMEN),0) FROM DPVGCVOLT WHERE FECHA = @FECHA GROUP BY COMBUSTIBLE", cnxconsola);

            cmd.Parameters.AddWithValue("@FECHA", fecha);

            FbDataReader reader = cmd.ExecuteReader();
            List<ExistenciaCombustible> listaExistencia= new();

            while (reader.Read())
            {
                listaExistencia.Add(new()
                {
                    IdComb = reader.GetInt32(0),
                    NombreCombustible = combustibles[reader.GetInt32(0)],
                    Volumen = (float)Math.Round(reader.GetFloat(1), 2)
                }); ;
            }

            cmd.Dispose();
            reader.Close();
            return listaExistencia;
        }

        public List<Compra> ObtenerComprasCombustible(DateTime fecha, Dictionary<int, string> combustibles, FbConnection cnxgasolinera, FbConnection cnxconsola)
        {
            FbCommand cmd = new("SELECT D.TIPO, D.FOLIODOC, E.COMBUSTIBLE, D.ID_PROV, P.RSOCIAL_PROV, " +
                                "COALESCE(D.VOLPEMEX,0), COALESCE(D.PRECIO,0), COALESCE(D.TOTAL,0), COALESCE(D.IVA,0), COALESCE(D.SUBTOTAL,0) " +
                                "FROM DPVGETAN E JOIN DPVGDOCU D ON E.FOLIO = D.FOLIOENTRADA JOIN DPVGPROV P ON P.ID_PROV = D.ID_PROV WHERE D.FECHA = @FECHA", cnxconsola);

            cmd.Parameters.AddWithValue("@FECHA", fecha);

            FbDataReader reader = cmd.ExecuteReader();
            List<Compra> listaCompra = new();
            Compra compra = new();

            while (reader.Read())
            {
                FbCommand cmdFlete = new(@"SELECT COALESCE(IMPORTEFLETE,0), COALESCE(IVAFLETE,0), COALESCE(IEPSPRODUCTO,0) FROM DGASCPMX WHERE FOLIOORIGEN = @FOLIOORIGEN", cnxgasolinera);
                cmdFlete.Parameters.AddWithValue("@FOLIOORIGEN", reader.GetInt32(1));
                FbDataReader reader1 = cmdFlete.ExecuteReader();

                if (reader1.Read())
                {
                    decimal Cantidad = Math.Round(reader.GetDecimal(5), 4);
                    decimal Iva = Math.Round(reader.GetDecimal(8), 4);
                    decimal Subtotal = Math.Round(reader.GetDecimal(9), 4);

                    decimal ImporteFlete = Math.Round(reader1.GetDecimal(0), 4);
                    decimal IvaFlete = Math.Round(reader1.GetDecimal(1), 4);
                    decimal IepsProducto = Math.Round(reader1.GetDecimal(2), 4);

                    decimal ImporteProducto = Subtotal - ImporteFlete;
                    decimal BaseProducto = Math.Round(ImporteProducto - IepsProducto, 4);
                    decimal Precio = Cantidad != 0m ? Math.Round(ImporteProducto / Cantidad, 4) : 0m;
                    decimal IvaProducto = Math.Round(Iva - IvaFlete, 4);

                    compra = new Compra()
                    {
                        Factura = reader.GetString(0) + '-' + reader.GetString(1),
                        IdCombustible = reader.GetInt32(2),
                        NombreCombustible = combustibles.TryGetValue(reader.GetInt32(2), out var n) ? n : string.Empty,
                        IdProveedor = reader.GetInt32(3),
                        NombreProveedor = reader.GetString(4),
                        Cantidad = Cantidad,
                        Precio = Precio + 0.0000m,
                        BaseProducto = BaseProducto + 0.0000m,
                        IvaProducto = IvaProducto + 0.0000m,
                        ImporteProducto = ImporteProducto + 0.0000m,
                        ImporteFlete = ImporteFlete + 0.0000m,
                        IvaFlete = IvaFlete + 0.0000m,
                        Subtotal = Subtotal + 0.0000m
                    };
                }

                listaCompra.Add(compra);
                cmdFlete.Dispose();
                reader1.Close();
            }

            cmd.Dispose();
            reader.Close();
            return listaCompra;
        }

        public List<ClienteCobranza> ObtenerClientesCobranza(DateTime fecha, FbConnection cnx)
        {
            FbCommand cmd = new(@"SELECT A.NOCLIE, A.TIPOMOV, A.FOLIO, A.CONCEPTO, ROUND(A.IMPORTE,2) AS IMPORTE, ROUND(A.IMPORTEMN,2) AS IMPORTEMN, A.MONEDA, A.PARIDAD,
                                    ROUND(A.IMPORTE * C.IVA / NULLIF(C.IMPORTE, 0), 2) AS IVA_ABONO,
                                    ROUND(A.IMPORTEMN * C.IVA * C.PARIDAD / NULLIF(C.IMPORTEMN, 0), 2) AS IVAMN
                                    FROM DCXCABON A LEFT JOIN DCXCCARG C ON C.SUCURSAL = A.SUCLCAR AND C.TIPOMOV = A.TIPOCAR AND C.FOLIO   = A.FOLIOCAR AND C.INDICE  = A.INDICECAR
                                    WHERE A.FECHA = @PFECHA AND A.DOCUMORIGEN = 'RCAJ' AND A.APLICADO = 'Si' ORDER BY A.NOCLIE, A.TIPOMOV, A.FOLIO", cnx);
            cmd.Parameters.AddWithValue("@PFECHA", fecha);
            FbDataReader reader = cmd.ExecuteReader();
            List<ClienteCobranza> clientes = new();

            while (reader.Read())
            {
                int idCliente = reader.GetInt32(0);

                ClienteCobranza? cliente = clientes.FirstOrDefault(c => c.IdCliente == idCliente);

                if (cliente == null)
                {
                    cliente = new ClienteCobranza
                    {
                        IdCliente = idCliente,
                        NombreCliente = ObtenerNombreCliente(idCliente, cnx)
                    };

                    clientes.Add(cliente);
                }

                cliente.Abonos.Add(new Abono
                {
                    TipoMovimiento = reader.GetString(1),
                    Folio = reader.GetInt32(2),
                    Concepto = reader.GetString(3),
                    Importe = reader.GetFloat(4),
                    ImporteMN = reader.GetFloat(5),
                    Moneda = reader.GetString(6),
                    Paridad = reader.GetFloat(7),
                    Iva = reader.GetFloat(8),
                    IvaMN = reader.GetFloat(9)
                });
            }

            reader.Close();
            cmd.Dispose();

            return clientes;
        }
    }

    public class Combustible
    {
        public int IdComb { get; set; }
        public string NombreComb { get; set; } = string.Empty;
        public float Volumen { get; set; }
        public float Precio { get; set; }
        public float Importe { get; set; }
    }

    public class Dispensario
    {
        public int Id { get; set; }
        public int IdDespachador { get; set; }
        public string NombreDespachador { get; set; } = string.Empty;
        public List<Combustible> Combustibles { get; set; } = new List<Combustible>();
        public List<Producto> Productos { get; set; } = new List<Producto>();
        public List<TipoPago> TiposDePago { get; set; } = new List<TipoPago>();
    }

    public class Producto
    {
        public int IdProducto { get; set; }
        public string NombreProducto { get; set; } = string.Empty;
        public float SaldoInicial { get; set; }
        public float Entradas { get; set; }
        public float Devolucion { get; set; }
        public float Ventas { get; set; }
        public float SaldoFinal { get; set; }
        public float Precio { get; set; }
        public float Importe { get; set; }
    }

    public class TipoPago
    {
        public int IdTipoPago { get; set; }
        public string NombreTipoPago { get; set; } = string.Empty;
        public float Importe { get; set; }
    }

    public class Cliente
    {
        public int IdCliente { get; set; }
        public string NombreCliente { get; set; } = string.Empty;
    }

    public class ClienteCredito : Cliente
    {
        public float Importe { get; set; }
    }

    public class ExistenciaCombustible
    {
        public int IdComb { get; set; }
        public string NombreCombustible { get; set; } = string.Empty;
        public float Volumen { get; set; }
    }

    public class Compra
    {
        public string Factura { get; set; } = string.Empty;
        public int IdCombustible { get; set; }
        public string NombreCombustible { get; set; } = string.Empty;
        public int IdProveedor { get; set; }
        public string NombreProveedor { get; set; } = string.Empty;
        public decimal Cantidad { get; set; }
        public decimal Precio { get; set; }
        public decimal BaseProducto { get; set; }
        public decimal IvaProducto { get; set; }
        public decimal ImporteProducto { get; set; }
        public decimal ImporteFlete { get; set; }
        public decimal IvaFlete { get; set; }
        public decimal Subtotal { get; set; }
        
    }

    public class ClienteCobranza : Cliente
    {
        public List<Abono> Abonos { get; set; } = new List<Abono>();
    }

    public class Abono
    {
        public string TipoMovimiento { get; set; } = string.Empty;
        public int Folio {  get; set; } = 0;
        public string Concepto {  get; set; } = string.Empty;
        public float Importe { get; set; }
        public float ImporteMN { get; set; }
        public string Moneda { get; set; } = string.Empty;
        public float Paridad { get; set; } = 0;
        public float Iva { get; set; }
        public float IvaMN { get; set; }

    }
}