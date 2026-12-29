# Kestrel Slots

CLI livre para alternar o tráfego entre duas instâncias ASP.NET Core/Kestrel
já executando atrás do Caddy. Versão experimental. Não instala aplicações,
não gerencia serviços Windows e não garante indisponibilidade zero.

O comando `promote` sem `--apply` é somente leitura. Com a opção, verifica
prontidão das instâncias e do proxy, substitui o fragmento dedicado, valida
a configuração completa do Caddy, recarrega e verifica o proxy. Se falhar,
tenta restaurar a rota anterior. Mantenha ambas as instâncias em execução.

Use o exemplo local e os comandos descritos no README principal. A rota lida
pelo comando `status` é a do arquivo, não uma confirmação do estado em memória
do Caddy. Teste em laboratório, com dados fictícios, antes de usar em produção.
Não exponha a API administrativa do Caddy. Nunca inclua credenciais,
certificados ou configurações reais nas contribuições.

A licença MIT proposta permite uso, modificação e distribuição, observados
seus termos. Não existe componente pago.

## Autor e comunidade

Criado e mantido por **Anderson Martins Boatto**.

- [LinkedIn](https://www.linkedin.com/in/andersonboatto/)
- [Instagram](https://www.instagram.com/andersonboatto/)
- [Boatto Code — Open Source (Discord)](https://discord.gg/AM5tEruF48) para discussões e colaboração na comunidade.
- [Issues no GitHub](https://github.com/AndersonBoatto/kestrel-slots/issues) para bugs reproduzíveis e sugestões.

Use `kestrel-slots --about` para consultar os links do autor pela CLI.
