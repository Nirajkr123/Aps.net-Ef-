using System.Security.Claims;
using System.Text;
using FirebaseAdmin;
using Google.Apis.Auth.OAuth2;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi;
using ASPCoreWebAPI.Repositories;
using ASPCoreWebAPI.Services;
using Npgsql;
using PdfSharp;
using PdfSharp.Fonts;

PdfSharpLicense.SetAgplLicense();

if (OperatingSystem.IsWindows())
{
    GlobalFontSettings.UseWindowsFontsUnderWindows = true;
}

var builder = WebApplication.CreateBuilder(args);

// Local development overrides. Ye file git me commit nahi hoti aur publish
// bhi nahi hoti. Isse backend ko kisi bhi environment/mode me (dotnet run,
// Visual Studio, ya bin se direct exe) chalane par local Postgres/JWT
// settings mil jaati hain. Env variables ko baad me re-add kiya hai taaki
// deployment (Render) par wo hi jeetein.
builder.Configuration
    .AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: false)
    .AddEnvironmentVariables();

// Firebase initialize (sirf ek baar)
var firebaseKeyPath = builder.Configuration["Firebase:ServiceAccountKeyPath"];
if (string.IsNullOrWhiteSpace(firebaseKeyPath))
{
    firebaseKeyPath = builder.Environment.IsDevelopment()
        ? Path.GetFullPath(Path.Combine(builder.Environment.ContentRootPath, "..", "serviceAccountKey.json"))
        : "/etc/secrets/serviceAccountKey.json";
}
if (File.Exists(firebaseKeyPath))
{
    FirebaseApp.Create(new AppOptions
    {
        Credential = GoogleCredential.FromFile(firebaseKeyPath)
    });
}
else
{
    Console.WriteLine($"[WARN] Firebase service account not found at '{firebaseKeyPath}'. Push notifications disabled.");
}
builder.Services.AddControllers();

var corsOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>();
if (corsOrigins is null || corsOrigins.Length == 0)
{
    corsOrigins =
    [
        "https://aps-net-ef-five.vercel.app",
        "http://localhost:3000"
    ];
}

builder.Services.AddCors(options =>
{
    options.AddPolicy("AllowReactApp", policy =>
    {
        // Development me localhost/127.0.0.1/LAN se kisi bhi port par
        // chalne wale frontend ko allow karo. Warna CRA kabhi 3001 par
        // khud shift ho jata hai ya browser 127.0.0.1 use karta hai aur
        // fetch CORS par block hokar "Server se connection nahi ho pa
        // raha" dikhata hai.
        if (builder.Environment.IsDevelopment())
        {
            policy.SetIsOriginAllowed(IsLocalDevOrigin);
        }
        else
        {
            policy.WithOrigins(corsOrigins);
        }

        policy.AllowAnyHeader()
              .AllowAnyMethod();
    });
});

static bool IsLocalDevOrigin(string origin)
{
    if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri))
        return false;

    if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
        return false;

    var host = uri.Host;

    if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
        host == "127.0.0.1" ||
        host == "::1")
        return true;

    // LAN IPs (phone/tablet se test karne ke liye)
    if (host.StartsWith("192.168.", StringComparison.Ordinal) ||
        host.StartsWith("10.", StringComparison.Ordinal))
        return true;

    if (host.StartsWith("172.", StringComparison.Ordinal) &&
        int.TryParse(host.Split('.')[1], out var second) &&
        second >= 16 && second <= 31)
        return true;

    return false;
}

var connectionString = builder.Configuration.GetConnectionString("DefaultConnection");
if (string.IsNullOrWhiteSpace(connectionString))
{
    throw new InvalidOperationException(
        "Connection string 'DefaultConnection' is not configured. " +
        "Set the ConnectionStrings__DefaultConnection environment variable.");
}

builder.Services.AddSingleton<NpgsqlDataSource>(
    NpgsqlDataSource.Create(connectionString)
);

builder.Services.AddMemoryCache();
builder.Services.AddSingleton<IUserStatusService, UserStatusService>();

builder.Services.AddScoped<IUserRepository, UserRepository>();
builder.Services.AddScoped<IStateRepository, StateRepository>();
builder.Services.AddScoped<IDistrictRepository, DistrictRepository>();
builder.Services.AddScoped<IDepartmentRepository, DepartmentRepository>();
builder.Services.AddScoped<IDesignationRepository, DesignationRepository>();
builder.Services.AddScoped<IEmployeeRepository, EmployeeRepository>();
builder.Services.AddScoped<IDocumentRepository, DocumentRepository>();
builder.Services.AddScoped<IEducationRepository, EducationRepository>();
builder.Services.AddScoped<IEmployeeDocumentRepository, EmployeeDocumentRepository>();
builder.Services.AddScoped<IAttendanceRepository, AttendanceRepository>();
builder.Services.AddScoped<IAttendanceConfigRepository, AttendanceConfigRepository>();
builder.Services.AddScoped<IAttendanceStateRepository, AttendanceStateRepository>();
builder.Services.AddScoped<IAttendanceStateService, AttendanceStateService>();
builder.Services.AddScoped<IAttendancePunchService, AttendancePunchService>();
builder.Services.AddScoped<IAttendanceOverrideService, AttendanceOverrideService>();
builder.Services.AddSingleton<IClock, SystemClock>();
builder.Services.AddSingleton<IAttendanceTimeZoneResolver, AttendanceTimeZoneResolver>();
builder.Services.AddScoped<IWorkLocationRepository, WorkLocationRepository>();
builder.Services.AddScoped<ILeaveRepository, LeaveRepository>();
builder.Services.AddScoped<ILeaveService, LeaveService>();
builder.Services.AddScoped<IShiftRepository, ShiftRepository>();
builder.Services.AddHttpClient<IReverseGeocodingService, ReverseGeocodingService>(client =>
{
    client.BaseAddress = new Uri("https://nominatim.openstreetmap.org/");
    client.Timeout = TimeSpan.FromSeconds(4);
    client.DefaultRequestHeaders.UserAgent.ParseAdd("ASPCoreWebAPI-Attendance/1.0");
    client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
});
builder.Services.AddScoped<INotificationRepository, NotificationRepository>();
builder.Services.AddScoped<INotificationService, NotificationService>();
builder.Services.AddScoped<IPayrollRepository, PayrollRepository>();
builder.Services.AddScoped<IAttendanceRegisterRepository, AttendanceRegisterRepository>();
builder.Services.AddScoped<IAttendanceRegisterService, AttendanceRegisterService>();
builder.Services.AddScoped<IPayrollService, PayrollService>();
builder.Services.AddScoped<IPayslipPdfService, PayslipPdfService>();
builder.Services.AddHostedService<PayrollJobWorker>();

builder.Services.AddOpenApi();

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "ASPCoreWebAPI",
        Version = "v1"
    });

    options.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Name = "Authorization",
        Type = SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "JWT",
        In = ParameterLocation.Header,
        Description = "Enter your JWT token (without the word 'Bearer')"
    });

    options.AddSecurityRequirement(document => new OpenApiSecurityRequirement
    {
        [new OpenApiSecuritySchemeReference("Bearer", document)] = []
    });
});

var jwtSettings = builder.Configuration.GetSection("Jwt");
var jwtKey = jwtSettings["Key"];
if (string.IsNullOrWhiteSpace(jwtKey))
{
    throw new InvalidOperationException(
        "Jwt:Key is not configured. Set the Jwt__Key environment variable.");
}

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            ValidIssuer = jwtSettings["Issuer"],
            ValidAudience = jwtSettings["Audience"],
            IssuerSigningKey = new SymmetricSecurityKey(
                Encoding.UTF8.GetBytes(jwtKey!)
            )
        };
        options.Events = new JwtBearerEvents
        {
            OnTokenValidated = async context =>
            {
                var userIdValue = context.Principal?.FindFirstValue(ClaimTypes.NameIdentifier);
                if (!int.TryParse(userIdValue, out var userId))
                {
                    context.Fail("The token does not identify a valid user.");
                    return;
                }

                var userStatusService = context.HttpContext.RequestServices
                    .GetRequiredService<IUserStatusService>();

                if (!await userStatusService.IsActiveAsync(
                        userId,
                        context.HttpContext.RequestAborted))
                {
                    context.Fail("The user account is inactive or unavailable.");
                }
            }
        };
    });

builder.Services.AddAuthorization();

builder.WebHost.ConfigureKestrel(options =>
{
    options.Limits.MaxRequestBodySize = 10 * 1024 * 1024; // 10MB
});

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    app.UseSwaggerUI(options =>
    {
        options.SwaggerEndpoint("/openapi/v1.json", "ASPCoreWebAPI V1");
        options.RoutePrefix = "swagger";
    });
}

// Development me frontend http://localhost:5083 par baat karta hai.
// HttpsRedirection yahan request ko https://localhost:7283 par bhej deta
// hai, jahan self-signed cert browser block kar deta hai aur frontend ko
// "Server se connection nahi ho pa raha" milta hai. Isliye sirf non-dev
// (deployment) me redirect karo.
if (!app.Environment.IsDevelopment())
{
    app.UseHttpsRedirection();
}

app.UseCors("AllowReactApp");

app.UseAuthentication();

app.UseAuthorization();

app.UseStaticFiles();

var uploadsPath = Path.Combine(builder.Environment.ContentRootPath, "uploads");
if (!Directory.Exists(uploadsPath))
    Directory.CreateDirectory(uploadsPath);
app.UseStaticFiles(new StaticFileOptions
{
    FileProvider = new Microsoft.Extensions.FileProviders.PhysicalFileProvider(uploadsPath),
    RequestPath = "/uploads"
});

app.MapControllers();

app.Run();

public partial class Program { }
