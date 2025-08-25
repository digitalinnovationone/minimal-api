using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi.Models;
using MinimalApi;
using MinimalApi.Dominio.Entidades;
using MinimalApi.Dominio.Enuns;
using MinimalApi.Dominio.Interfaces;
using MinimalApi.Dominio.ModelViews;
using MinimalApi.Dominio.Servicos;
using MinimalApi.DTOs;
using MinimalApi.Infraestrutura.Db;

public class Startup
{
    private readonly string _jwtKey;

    public IConfiguration Config { get; }

    public Startup(IConfiguration configuration)
    {
        Config = configuration;
        _jwtKey = Config.GetSection("Jwt")?.Value ?? string.Empty;
    }

    public void ConfigureServices(IServiceCollection services)
    {
        // Configuração JWT
        services.AddAuthentication(opt =>
        {
            opt.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
            opt.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
        })
        .AddJwtBearer(opt =>
        {
            opt.TokenValidationParameters = new TokenValidationParameters
            {
                ValidateIssuer = false,
                ValidateAudience = false,
                ValidateLifetime = true,
                IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_jwtKey))
            };
        });

        services.AddAuthorization();

        // Injeção de dependência
        services.AddScoped<IAdministradorServico, AdministradorServico>();
        services.AddScoped<IVeiculoServico, VeiculoServico>();

        // Swagger
        services.AddEndpointsApiExplorer();
        services.AddSwaggerGen(cfg =>
        {
            cfg.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
            {
                Description = "Informe o token JWT",
                Name = "Authorization",
                In = ParameterLocation.Header,
                Type = SecuritySchemeType.Http,
                Scheme = "bearer",
                BearerFormat = "JWT"
            });

            cfg.AddSecurityRequirement(new OpenApiSecurityRequirement
            {
                {
                    new OpenApiSecurityScheme
                    {
                        Reference = new OpenApiReference 
                        { 
                            Type = ReferenceType.SecurityScheme, 
                            Id = "Bearer" 
                        }
                    },
                    Array.Empty<string>()
                }
            });
        });

        // Banco de Dados
        services.AddDbContext<DbContexto>(opt =>
        {
            var conn = Config.GetConnectionString("MySql");
            opt.UseMySql(conn, ServerVersion.AutoDetect(conn));
        });

        // CORS
        services.AddCors(opt =>
        {
            opt.AddDefaultPolicy(policy =>
            {
                policy.AllowAnyOrigin()
                      .AllowAnyMethod()
                      .AllowAnyHeader();
            });
        });
    }

    public void Configure(IApplicationBuilder app, IWebHostEnvironment env)
    {
        app.UseSwagger();
        app.UseSwaggerUI();

        app.UseRouting();

        app.UseAuthentication();
        app.UseAuthorization();

        app.UseCors();

        app.UseEndpoints(endpoints =>
        {
            // --- HOME ---
            endpoints.MapGet("/", () => Results.Json(new Home()))
                .AllowAnonymous()
                .WithTags("Home");

            // --- ADMINISTRADORES ---
            string CriarToken(Administrador adm)
            {
                if (string.IsNullOrEmpty(_jwtKey)) return string.Empty;

                var credenciais = new SigningCredentials(
                    new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_jwtKey)),
                    SecurityAlgorithms.HmacSha256
                );

                var claims = new[]
                {
                    new Claim("Email", adm.Email),
                    new Claim("Perfil", adm.Perfil),
                    new Claim(ClaimTypes.Role, adm.Perfil)
                };

                var jwt = new JwtSecurityToken(
                    claims: claims,
                    expires: DateTime.Now.AddDays(1),
                    signingCredentials: credenciais
                );

                return new JwtSecurityTokenHandler().WriteToken(jwt);
            }

            endpoints.MapPost("/administradores/login",
                ([FromBody] LoginDTO dto, IAdministradorServico service) =>
                {
                    var administrador = service.Login(dto);
                    if (administrador == null)
                        return Results.Unauthorized();

                    return Results.Ok(new AdministradorLogado
                    {
                        Email = administrador.Email,
                        Perfil = administrador.Perfil,
                        Token = CriarToken(administrador)
                    });
                })
                .AllowAnonymous()
                .WithTags("Administradores");

            endpoints.MapGet("/administradores",
                ([FromQuery] int? pagina, IAdministradorServico service) =>
                {
                    var lista = service.Todos(pagina)
                                       .Select(a => new AdministradorModelView
                                       {
                                           Id = a.Id,
                                           Email = a.Email,
                                           Perfil = a.Perfil
                                       }).ToList();

                    return Results.Ok(lista);
                })
                .RequireAuthorization(new AuthorizeAttribute { Roles = "Adm" })
                .WithTags("Administradores");

            endpoints.MapGet("/administradores/{id}",
                ([FromRoute] int id, IAdministradorServico service) =>
                {
                    var adm = service.BuscaPorId(id);
                    if (adm == null) return Results.NotFound();

                    return Results.Ok(new AdministradorModelView
                    {
                        Id = adm.Id,
                        Email = adm.Email,
                        Perfil = adm.Perfil
                    });
                })
                .RequireAuthorization(new AuthorizeAttribute { Roles = "Adm" })
                .WithTags("Administradores");

            endpoints.MapPost("/administradores",
                ([FromBody] AdministradorDTO dto, IAdministradorServico service) =>
                {
                    var erros = new ErrosDeValidacao { Mensagens = new List<string>() };

                    if (string.IsNullOrWhiteSpace(dto.Email))
                        erros.Mensagens.Add("Email não pode ser vazio");

                    if (string.IsNullOrWhiteSpace(dto.Senha))
                        erros.Mensagens.Add("Senha não pode ser vazia");

                    if (dto.Perfil == null)
                        erros.Mensagens.Add("Perfil não pode ser vazio");

                    if (erros.Mensagens.Any())
                        return Results.BadRequest(erros);

                    var novoAdm = new Administrador
                    {
                        Email = dto.Email,
                        Senha = dto.Senha,
                        Perfil = dto.Perfil?.ToString() ?? Perfil.Editor.ToString()
                    };

                    service.Incluir(novoAdm);

                    return Results.Created($"/administrador/{novoAdm.Id}", new AdministradorModelView
                    {
                        Id = novoAdm.Id,
                        Email = novoAdm.Email,
                        Perfil = novoAdm.Perfil
                    });
                })
                .RequireAuthorization(new AuthorizeAttribute { Roles = "Adm" })
                .WithTags("Administradores");

            // --- VEÍCULOS ---
            ErrosDeValidacao ValidarVeiculo(VeiculoDTO dto)
            {
                var erros = new ErrosDeValidacao { Mensagens = new List<string>() };

                if (string.IsNullOrWhiteSpace(dto.Nome))
                    erros.Mensagens.Add("Nome não pode ser vazio");

                if (string.IsNullOrWhiteSpace(dto.Marca))
                    erros.Mensagens.Add("Marca não pode ser vazia");

                if (dto.Ano < 1950)
                    erros.Mensagens.Add("Ano inválido, permitido somente >= 1950");

                return erros;
            }

            endpoints.MapPost("/veiculos",
                ([FromBody] VeiculoDTO dto, IVeiculoServico service) =>
                {
                    var erros = ValidarVeiculo(dto);
                    if (erros.Mensagens.Any())
                        return Results.BadRequest(erros);

                    var veiculo = new Veiculo
                    {
                        Nome = dto.Nome,
                        Marca = dto.Marca,
                        Ano = dto.Ano
                    };

                    service.Incluir(veiculo);

                    return Results.Created($"/veiculo/{veiculo.Id}", veiculo);
                })
                .RequireAuthorization(new AuthorizeAttribute { Roles = "Adm,Editor" })
                .WithTags("Veiculos");

            endpoints.MapGet("/veiculos",
                ([FromQuery] int? pagina, IVeiculoServico service) =>
                {
                    return Results.Ok(service.Todos(pagina));
                })
                .RequireAuthorization()
                .WithTags("Veiculos");

            endpoints.MapGet("/veiculos/{id}",
                ([FromRoute] int id, IVeiculoServico service) =>
                {
                    var veiculo = service.BuscaPorId(id);
                    return veiculo == null ? Results.NotFound() : Results.Ok(veiculo);
                })
                .RequireAuthorization(new AuthorizeAttribute { Roles = "Adm,Editor" })
                .WithTags("Veiculos");

            endpoints.MapPut("/veiculos/{id}",
                ([FromRoute] int id, VeiculoDTO dto, IVeiculoServico service) =>
                {
                    var veiculo = service.BuscaPorId(id);
                    if (veiculo == null) return Results.NotFound();

                    var erros = ValidarVeiculo(dto);
                    if (erros.Mensagens.Any())
                        return Results.BadRequest(erros);

                    veiculo.Nome = dto.Nome;
                    veiculo.Marca = dto.Marca;
                    veiculo.Ano = dto.Ano;

                    service.Atualizar(veiculo);

                    return Results.Ok(veiculo);
                })
                .RequireAuthorization(new AuthorizeAttribute { Roles = "Adm" })
                .WithTags("Veiculos");

            endpoints.MapDelete("/veiculos/{id}",
                ([FromRoute] int id, IVeiculoServico service) =>
                {
                    var veiculo = service.BuscaPorId(id);
                    if (veiculo == null) return Results.NotFound();

                    service.Apagar(veiculo);

                    return Results.NoContent();
                })
                .RequireAuthorization(new AuthorizeAttribute { Roles = "Adm" })
                .WithTags("Veiculos");
        });
    }
}
