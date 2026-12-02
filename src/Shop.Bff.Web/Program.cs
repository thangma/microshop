using Shop.Bff.Web;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

WebBffApplication.Configure(builder);

WebApplication app = builder.Build();

WebBffApplication.Map(app);

app.Run();
