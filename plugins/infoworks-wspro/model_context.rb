# Explicit deployment metadata, keyed to database + network identity. Never infer CRS.
require 'json'
require 'base64'
require_relative 'target_inspection'
module CCTechModelContext
  def self.capture(app)
    identity=CCTechTargetInspection.identity(app)
    context={'unitMode'=>'wspro-native','coordinateSystem'=>nil,'elevationDatum'=>nil,'profileRevision'=>nil}
    path=File.join(ENV.fetch('LOCALAPPDATA'),'CCTech','AccWaterConnectorDesktop','model-contexts.json')
    return context unless File.file?(path)
    raise 'Model context configuration exceeds 1 MiB' if File.size(path)>1024*1024
    entries=JSON.parse(File.read(path)).fetch('profiles')
    matches=entries.select { |p| p['target']==identity }
    raise 'Duplicate model context profiles' if matches.length>1
    return context if matches.empty?
    profile=matches.first
    ['coordinateSystem','elevationDatum','profileRevision'].each do |key|
      value=profile[key]
      raise "Invalid model context #{key}" unless value.is_a?(String) && !value.strip.empty? && value.length<=200 && value !~ /[\x00-\x1f]/
      context[key]=value
    end
    context
  end
end
