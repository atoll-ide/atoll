<?php
// PHP mixed with HTML, typical for WordPress themes
declare(strict_types=1);

namespace Demo\Theme;

final class Greeting
{
    public const VERSION = '1.2.0';

    public function __construct(private string $name = 'мир') {}

    public function render(int $times = 3): string
    {
        $out = [];
        for ($i = 0; $i < $times; $i++) {
            $out[] = sprintf("Привет, %s! #%d", htmlspecialchars($this->name), $i + 1);
        }
        return implode('<br>', $out);
    }
}

add_action('wp_head', function (): void {
    echo '<meta name="generator" content="demo">';
});

$greeting = new Greeting('WordPress');
?>
<!doctype html>
<html lang="ru">
  <body class="<?= esc_attr('home') ?>">
    <h1><?php echo $greeting->render(2); ?></h1>
  </body>
</html>
