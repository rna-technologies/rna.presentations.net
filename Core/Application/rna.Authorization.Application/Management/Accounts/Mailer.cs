using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MimeKit;
using rna.Notifications.Email;

namespace rna.Authorization.Application.Management.Accounts;

/// <summary>
/// Sends the Authorization emails (password reset, contact codes) with the SMTP settings of EmailConnection in
/// appsettings. Unlike System.Net.Mail (the rna IEmailService), it also speaks TLS-on-connect (port 465), and when the
/// configured port does not answer it tries 465: some hosts (e.g. Exim on mail.ghanapublishing.com) only answer there.
/// </summary>
public sealed class Mailer(IServiceProvider services, ILogger<Mailer> logger)
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    public async Task SendAsync(string to, string subject, string text, CancellationToken cancel = default)
    {
        var config = services.GetService<IEmailService>()?.EmailConfiguration
            ?? throw new InvalidOperationException("email is not set up on the server");

        var message = new MimeMessage();
        message.From.Add(new MailboxAddress(config.DefaultSenderName, config.DefaultSenderAddress));
        message.To.Add(MailboxAddress.Parse(to));
        message.Subject = subject;
        message.Body = new TextPart("plain") { Text = text };

        var attempts = new List<(int Port, SecureSocketOptions Security)> { (config.SmtpPort, Security(config.SmtpPort, config.EnableSsl)) };
        if (config.SmtpPort != 465) attempts.Add((465, SecureSocketOptions.SslOnConnect));

        Exception? last = null;
        foreach (var (port, security) in attempts)
        {
            try
            {
                using var client = new SmtpClient { Timeout = (int)Timeout.TotalMilliseconds };
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
                limit.CancelAfter(Timeout);
                await client.ConnectAsync(config.SmtpServer, port, security, limit.Token).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(config.SmtpUsername))
                    await client.AuthenticateAsync(config.SmtpUsername, config.SmtpPassword, limit.Token).ConfigureAwait(false);
                await client.SendAsync(new MailKit.SendRequest(message), limit.Token).ConfigureAwait(false);
                await client.DisconnectAsync(true, limit.Token).ConfigureAwait(false);
                return;
            }
            catch (Exception ex) when (ex is not AuthenticationException and not SmtpCommandException)
            {
                // Could not reach or talk to the server on this port: try the next one.
                logger.LogWarning(ex, "Email to {To} could not go through {Server}:{Port}", to, config.SmtpServer, port);
                last = ex;
            }
            catch (Exception ex)
            {
                // The server answered and refused (wrong password, rejected address): another port will not help.
                logger.LogError(ex, "Email to {To} was refused by {Server}:{Port}", to, config.SmtpServer, port);
                throw new InvalidOperationException(ex.Message, ex);
            }
        }
        throw new InvalidOperationException(last is OperationCanceledException
            ? $"the mail server {config.SmtpServer} did not answer"
            : last?.Message ?? "it could not be sent", last);
    }

    private static SecureSocketOptions Security(int port, bool ssl) =>
        port == 465 ? SecureSocketOptions.SslOnConnect : ssl ? SecureSocketOptions.StartTls : SecureSocketOptions.StartTlsWhenAvailable;
}
